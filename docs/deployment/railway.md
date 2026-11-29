# Despliegue en Railway

La API se despliega desde la raíz del repositorio mediante el `Dockerfile` incluido. El repositorio usa .NET 10, por lo que la imagen se construye con .NET SDK 10 y se ejecuta con ASP.NET Core Runtime 10.

## Servicios

1. Crea un servicio PostgreSQL en el proyecto Railway.
2. Crea un servicio para este repositorio y deja que Railway detecte `Dockerfile`.
3. Agrega un dominio público al servicio de API.
4. Configura el health check como `/health`; `railway.json` ya lo declara.

`PrettyWoman.Workers` no se inicia en la imagen de API. Si los workers deben ejecutarse en producción, crea un segundo servicio Railway desde el mismo repositorio con su propia imagen o comando de inicio.

## Variables de Railway

Configura estas variables en el servicio de API. Los nombres con `__` se convierten a secciones anidadas de configuración de ASP.NET Core.

| Variable | Valor |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ConnectionStrings__DefaultConnection` | `Host=${{Postgres.PGHOST}};Port=${{Postgres.PGPORT}};Database=${{Postgres.PGDATABASE}};Username=${{Postgres.PGUSER}};Password=${{Postgres.PGPASSWORD}};SSL Mode=Require;Trust Server Certificate=true` (sustituye `Postgres` por el nombre exacto del servicio). |
| `Jwt__Key` | Secreto aleatorio de al menos 32 caracteres. |
| `Jwt__Issuer` | Identificador del emisor de tokens, por ejemplo `PrettyWoman.Api`. |
| `Jwt__Audience` | Identificador del cliente que consume los tokens. |
| `Cors__AdminOrigins__0` | Origen HTTPS exacto del frontend administrativo, por ejemplo `https://admin.example.com`. |
| `SeedAdmin__Username` | Nombre de usuario del administrador inicial, usado para iniciar sesión. |
| `SeedAdmin__Email` | Correo del administrador inicial, solo mientras la base todavía no tenga administrador. |
| `SeedAdmin__Password` | Contraseña fuerte del administrador inicial. |
| `SeedAdmin__Name` | Opcional; nombre del administrador inicial. |
| `SeedAdmin__Lastname` | Opcional; apellido del administrador inicial. |
| `R2Media__ServiceUrl` | Endpoint S3 de Cloudflare R2. |
| `R2Media__AccessKeyId` | Access key de R2. |
| `R2Media__SecretAccessKey` | Secret access key de R2. |
| `R2Media__PublicBucketName` | Bucket público de variantes de catálogo. |
| `R2Media__PrivateBucketName` | Bucket privado para evidencias. |
| `R2Media__PublicBaseUrl` | Dominio HTTPS que expone exclusivamente el bucket público. |

Railway proporciona `PORT` automáticamente. La aplicación lo usa para escuchar en `0.0.0.0`; no configures un valor fijo. `ASPNETCORE_URLS` es opcional porque el contenedor usa `http://+:8080` fuera de Railway y `PORT` tiene precedencia en Railway.

Para `ConnectionStrings__DefaultConnection`, usa referencias de variables al servicio PostgreSQL, no una URL pública ni una credencial escrita en el repositorio. `DATABASE_URL` usa el formato `postgresql://...`, que no es el formato de cadena de conexión que espera Npgsql.

## Rate limiting

La API limita solicitudes globalmente por tipo de operación, con una ventana deslizante de un minuto. Solo existen cuatro buckets de límite, por lo que no se acumula estado por cada IP que contacte la API. Los valores predeterminados son:

| Tipo de solicitud | Límite por IP |
| --- | ---: |
| `POST /api/v1/auth/login` | 30 por minuto |
| Lecturas `GET` y `HEAD` | 300 por minuto |
| Escrituras | 100 por minuto |
| Creación o modificación de imágenes | 10 por minuto |
| Health checks | Sin límite |

Puedes ajustar los valores mediante variables opcionales de Railway, por ejemplo `RateLimiting__ReadPermitLimit=180` o `RateLimiting__ImagePermitLimit=5`. También están disponibles `RateLimiting__LoginPermitLimit`, `RateLimiting__WritePermitLimit`, `RateLimiting__WindowSeconds` y `RateLimiting__SegmentsPerWindow`.

El contador vive en memoria de cada instancia. Con una sola réplica de Railway funciona como se describe; si escalas a varias réplicas y necesitas un límite global, se deberá usar un almacén compartido como Redis.

## Migraciones

La imagen genera un bundle autocontenido de EF Core llamado `efbundle`. Railway ejecuta `./efbundle` como **pre-deploy command** antes de iniciar una nueva instancia de la API. El bundle lee `ConnectionStrings__DefaultConnection` desde el entorno.

Si una migración falla, Railway no publica la nueva versión. La API no ejecuta `Database.Migrate()` al arrancar; así se evita que varias réplicas intenten cambiar el esquema a la vez.

Antes de desplegar una migración, ejecuta localmente:

```bash
make pending-model-changes
make migrate
```

## Health checks y HTTPS

- `GET /health/live` verifica que el proceso está vivo, sin acceder a dependencias.
- `GET /health/ready` verifica la conexión con PostgreSQL.
- `GET /health` es el endpoint de Railway y también verifica PostgreSQL.

Railway termina TLS antes de reenviar la solicitud a la API. La aplicación procesa `X-Forwarded-Proto` y `X-Real-IP` únicamente desde los proxies configurados, incluido el rango `100.0.0.0/8` de Railway. Por defecto, el límite de solicitudes del catálogo usa la dirección resultante. Si hay otros proxies intermedios, comprueba que esa dirección corresponda al cliente.

### Vistas previas detrás de Cloudflare Workers

Si el Worker del catálogo reenvía `/compartir/*` a Railway, configura la identidad del visitante para que las vistas previas tengan un límite por cliente.

1. En el servicio de la API de Railway, guarda un secreto aleatorio como `Catalog__PreviewProxySecret`.
2. En el Worker del catálogo, guarda el mismo valor como secreto `CATALOG_PREVIEW_PROXY_SECRET`. Configura `CATALOG_API_ORIGIN` con el origen HTTPS de la API.
3. En cada solicitud de vista previa, el Worker debe crear sus propios encabezados y descartar cualquier `X-Catalog-Client-IP` o `X-Catalog-Preview-Key` recibido del visitante. Debe sobrescribir `X-Catalog-Client-IP` con la dirección obtenida de una fuente de confianza, como `CF-Connecting-IP` proporcionado por Cloudflare, y solo entonces añadir `X-Catalog-Preview-Key` con el secreto configurado. Si no dispone de una IP de confianza, debe omitir ambos encabezados.

La API usa esa IP solo para solicitudes `GET` o `HEAD` bajo `/compartir/*`, cuando recibe una sola IP válida y una sola clave que coincide con el secreto. Si falta el secreto o alguno de los encabezados, o si son inválidos, usa la IP resuelta por Railway. Si Railway resuelve una misma IP del Worker para varios visitantes, esos visitantes pueden compartir cuota.

Después del despliegue, comprueba desde dos clientes con IP distintas que las vistas previas lleguen con identidades separadas. Haz la prueba del límite en un entorno de pruebas con una cuota baja.

## Archivos e imágenes

No uses el filesystem del contenedor para imágenes, comprobantes ni datos de negocio: Railway puede reemplazar el contenedor en cualquier despliegue o reinicio. La implementación actual envía únicamente las variantes generadas a Cloudflare R2; el original se procesa en memoria y el stream de subida, junto con la exportación XLSX, es temporal.

ASP.NET Core Data Protection usa un key ring temporal en el contenedor. Esto no afecta los JWT emitidos, pero tokens basados en Data Protection (por ejemplo, recuperación de contraseña) se invalidan tras un redeploy y no se comparten entre réplicas. Si se habilitan esos flujos o se escala la API, persiste esas claves en un almacén compartido antes de hacerlo.

## Limpieza semanal

Crea un servicio vacío en el mismo proyecto y configura sus ajustes antes de conectarlo al repositorio del backend.

- **Servicio nuevo:** Railway ya no permite activar **Config as Code** heredado. Configura el worker desde el panel.
- **Servicio que ya usa Config as Code heredado:** antes de conectar el repositorio o habilitar un despliegue automático, selecciona explícitamente `/railway.worker.json` en **Railway Config File**. Con la ruta por defecto, Railway puede aplicar el `railway.json` de la raíz, que selecciona el Dockerfile de la API, ejecuta `./efbundle` y espera `/health`. En este modo, los valores del archivo prevalecen sobre los del panel.

Configura también estos valores en el panel para que el worker pueda funcionar sin el archivo heredado:

- Usa los ajustes del servicio para definir `RAILWAY_DOCKERFILE_PATH=Dockerfile.worker`, **Cron Schedule** con `0 8 * * 0` y política de reinicio **Never**. El horario corresponde al domingo a las 02:00 en Nicaragua (08:00 UTC).
- Configura `SIXLABORS_LICENSE_KEY` como variable del servicio de limpieza para compilar en Release. Usa la misma clave que usa el build de la API.
- Configura `ConnectionStrings__DefaultConnection` con las mismas referencias privadas a PostgreSQL que usa la API. Deja el dominio público, el healthcheck HTTP y el comando de migración sin configurar.

Railway deja de aplicar **Config as Code** heredado el **1 de diciembre de 2026**. Migra la configuración heredada antes del corte y confirma que los ajustes del servicio sigan vigentes. Consulta la [guía de migración de Railway](https://docs.railway.com/infrastructure-as-code#migrating-from-config-as-code).

Antes del primer despliegue, revisa la configuración efectiva del worker. Para la configuración desde el panel, selecciona el `Dockerfile` de la raíz y define `PRETTYWOMAN_DOCKER_TARGET=worker` solo en el servicio de limpieza. Confirma que el build publique `PrettyWoman.Workers.csproj` y que el despliegue mantenga el cron `0 8 * * 0`. Si el build publica `PrettyWoman.Api.csproj` o el despliegue tiene `./efbundle` o `/health`, corrige la configuración del servicio antes de activarlo.

Despliega primero la API con la coordinación de rotación incluida y confirma que las migraciones estén aplicadas antes de activar el cron. El worker registra los totales eliminados y termina después de cada ejecución.

Se eliminan por completo las selecciones de catálogo vencidas. Después del borrado, sus enlaces responden HTTP 404 y sus claves de idempotencia se pueden volver a usar. También se eliminan los refresh tokens vencidos de familias sin tokens activos. Los antecedentes de una familia activa se conservan para detectar la reutilización de tokens. El worker elimina los refresh tokens en lotes de hasta 1000 y libera el bloqueo al confirmar cada lote. Si hay rotaciones en curso, libera la transacción y reintenta tras una pausa de hasta 100 ms. Deja de iniciar lotes después de 10 segundos, o antes si PostgreSQL cancela un lote por timeout. Luego continúa con la limpieza de selecciones.
