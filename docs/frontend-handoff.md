# Frontend Handoff - Pretty Woman Admin

Este documento sirve como puente entre el backend y el futuro frontend administrativo.
Por ahora vive en el repo del backend porque aqui estan las reglas de negocio, casos de uso y contratos API.
Cuando exista `Pretty-Woman_Frontend_Admin`, puede copiarse o dividirse alla en documentos de producto/UI.

## Alcance inicial

El frontend inicial sera una aplicacion administrativa interna en React.
No incluye tienda publica para clientas en esta etapa.

Si mas adelante se construye una experiencia publica para clientas, conviene crear otro proyecto separado, por ejemplo `Pretty-Woman_Frontend_Store`, porque tendra objetivos distintos: catalogo visual, carrito, checkout, SEO y rutas publicas.

## Usuarios

### Admin

Responsable de administrar el sistema completo.

Puede trabajar con:

- Usuarios y accesos.
- Productos, categorias, subcategorias y tallas.
- Proveedores y compras.
- Inventario.
- Ventas, reservas, descuentos, cambios y cancelaciones.
- Clientes.
- Finanzas, gastos, prestamos y reportes.
- Catalogos operativos como agencias de envio, terminales de pago y categorias de gasto.

### Vendedor

Responsable de la operacion diaria de venta.

Puede trabajar con:

- Login.
- Busqueda de productos.
- Consulta de stock disponible.
- Clientes.
- Creacion de ventas.
- Reservas de productos.
- Pagos de venta.
- Entregas/envios.
- Cambios o cancelaciones segun permisos definidos.

## Modulos del frontend admin
| Modulo | Objetivo | Roles principales | Estado esperado |
|---|---|---|---|
| Autenticacion | Iniciar sesion y administrar acceso | Admin, Vendedor | Necesario para MVP |
| Dashboard | Ver resumen operativo del negocio | Admin, Vendedor | Necesario para MVP |
| Productos | Consultar catalogo, detalle, filtros y stock | Admin, Vendedor | Necesario para MVP |
| Catalogos | Gestionar categorias, subcategorias y tallas | Admin | Necesario para inventario |
| Clientes | Crear, editar, bloquear y consultar clientas | Admin, Vendedor | Necesario para ventas |
| Compras | Crear ordenes, tracking y recepcion de productos | Admin | Necesario para inventario |
| Inventario | Ver disponibilidad y problemas de inventario | Admin, Vendedor | Necesario para operacion |
| Ventas | Crear ventas, detalles, pagos y entregas | Admin, Vendedor | Necesario para MVP |
| Reservas | Registrar ventas confirmadas para retiro o envío futuro | Admin, Vendedor | Necesario para operacion |
| Descuentos | Gestionar campanas y descuentos manuales | Admin, Vendedor con permisos | Necesario para ventas |
| Finanzas | Ver balance, movimientos, gastos y prestamos | Admin | Posterior al MVP si se prioriza ventas primero |
| Configuracion | Agencias, terminales, proveedores y categorias de gasto | Admin | Segun necesidad operativa |

## Mapa inicial de pantallas
| Modulo | Pantalla | Roles | Acciones principales | Datos necesarios | Endpoints relacionados |
|---|---|---|---|---|---|
| Autenticacion | Login | Admin, Vendedor | Iniciar sesion, renovar y cerrar sesion | Credenciales y sesion | `POST /api/v1/auth/login`, `POST /api/v1/auth/refresh`, `POST /api/v1/auth/logout` |
| Autenticacion | Usuarios | Admin | Listar, filtrar, crear, actualizar, desbloquear, deshabilitar y habilitar usuario | Usuarios, roles/permisos y estado | `GET /api/v1/auth/users`, `POST /api/v1/auth/users`, `PUT /api/v1/auth/users/{id}`, `POST /api/v1/auth/users/{id}/unlock`, `POST /api/v1/auth/users/{id}/disable`, `POST /api/v1/auth/users/{id}/enable` |
| Dashboard | Resumen | Admin, Vendedor | Ver ventas, pagos, reservas, entregas e incidencias | Ventas, cobros, reservas, entregas e incidencias; el bloque financiero es exclusivo de Admin | `GET /api/v1/dashboard/summary` |
| Finanzas | Tasa de cambio vigente | Admin, Vendedor | Consultar la tasa bancaria y de tienda activa | Tasa de cambio vigente | `GET /api/v1/exchange-rates/current` |
| Productos | Lista de productos | Admin, Vendedor | Buscar, filtrar, paginar, abrir detalle | Productos, categoria, subcategoria, talla, stock | `GET /api/v1/products` |
| Productos | Exportar productos | Admin, Vendedor | Descargar catálogo filtrado en Excel | Productos y variantes | `GET /api/v1/products/export` |
| Productos | Detalle de producto | Admin, Vendedor | Ver informacion completa, disponibilidad, imágenes e historial | Producto, variantes, stock, imágenes, movimientos | `GET /api/v1/products/{productId}`, rutas de imágenes e inventario del producto |
| Catalogos | Categorias | Admin | Listar, crear, editar | Categorias | `GET /api/v1/categories`, `POST /api/v1/categories`, `PUT /api/v1/categories/{id}` |
| Catalogos | Subcategorias | Admin | Listar, filtrar por categoria, crear, editar | Subcategorias, categorias | `GET /api/v1/subcategories`, `GET /api/v1/categories/{id}/subcategories`, `POST /api/v1/subcategories`, `PUT /api/v1/subcategories/{id}` |
| Catalogos | Tallas | Admin | Listar, crear, editar | Tallas | `GET /api/v1/sizes`, `POST /api/v1/sizes`, `PUT /api/v1/sizes/{id}` |
| Clientes | Lista de clientes | Admin, Vendedor | Buscar, ver detalle, crear, editar | Clientes | `GET /api/v1/clients`, `POST /api/v1/clients`, `PUT /api/v1/clients/{id}` |
| Clientes | Estado de cliente | Admin | Bloquear, desbloquear | Cliente, motivo de bloqueo | `PATCH /api/v1/clients/{id}/block`, `PATCH /api/v1/clients/{id}/unblock` |
| Ventas | Crear envío | Admin, Vendedor | Seleccionar municipio y agencia, registrar dirección y costo de envío | Municipios, departamentos y agencias de envío | `GET /api/v1/municipalities`, `GET /api/v1/municipalities?departmentId={departmentId}`, `GET /api/v1/deliveryagencies`, `POST /api/v1/sales/{id}/deliveries` |
| Compras | Ordenes | Admin | Listar, filtrar, crear, editar, ver detalle | Ordenes, proveedores, estados y tracking | `GET /api/v1/orders`, `GET /api/v1/orders/statuses`, `POST /api/v1/orders`, `PUT /api/v1/orders/{id}` |
| Compras | Compañías de envío | Admin, Vendedor | Consultar compañías disponibles para registrar tracking | Compañías de envío | `GET /api/v1/shipping-companies` |
| Compras | Tracking de orden | Admin | Agregar, editar, eliminar y consultar tracking | Orden, numeros de tracking | `GET /api/v1/orders/{id}/tracking-numbers`, `POST /api/v1/orders/{id}/tracking-numbers`, `PUT /api/v1/orders/{id}/tracking-numbers/{trackingId}`, `DELETE /api/v1/orders/{id}/tracking-numbers/{trackingId}` |
| Compras | Tracking global | Admin | Listar y filtrar trackings de todas las órdenes | Trackings, órdenes y compañías de envío | `GET /api/v1/tracking-numbers` |
| Compras | Recepcion de productos | Admin | Listar y consultar recepciones, registrar recepción parcial/completa, corregir flete, pesos, precios de venta, trackings y sobrantes | Orden, productos recibidos, cantidades, pesos, trackings y flete | `GET /api/v1/orders/{orderId}/receipts`, `GET /api/v1/orders/{orderId}/receipts/{receiptId}`, `POST /api/v1/orders/{orderId}/receipts`, `PATCH /api/v1/orders/{orderId}/receipts/{receiptId}` |
| Compras | Faltantes y reembolso | Admin | Cerrar cantidades que el proveedor confirmó que no llegarán; registrar reembolso posterior | Orden, variantes pendientes, pérdida y reembolso | `POST /api/v1/orders/{id}/shortages/close`, `POST /api/v1/orders/{id}/supplier-refund` |
| Ventas | Postventa | Admin, Vendedor según la acción | Registrar cambios y su entrega. Admin también gestiona devoluciones, reembolsos y liquidaciones. | Venta, líneas, inventario, pagos y entregas | Rutas `/sales/{id}/selection-holds`, `/exchanges`, `/returns` y reembolsos de pago |
| Proveedores | Proveedores | Admin | Listar, crear, editar | Proveedores | `GET /api/v1/suppliers`, `POST /api/v1/suppliers`, `PUT /api/v1/suppliers/{id}` |
| Descuentos | Campanas | Admin | Listar, crear, editar, cancelar y reactivar | Campanas de descuento | `GET /api/v1/discountcampaigns`, `POST /api/v1/discountcampaigns`, `PUT /api/v1/discountcampaigns/{id}`, `PATCH /api/v1/discountcampaigns/{id}/cancel`, `PATCH /api/v1/discountcampaigns/{id}/reactivate` |
| Finanzas | Balance | Admin | Ver balance actual | Balance financiero | `GET /api/v1/finances/current-balance` |
| Finanzas | Resumen mensual | Admin | Consultar ingresos, ganancia, gastos y utilidad por año/mes | Resumen financiero mensual con totales anuales y general | `GET /api/v1/finances/monthly-summary` |
| Finanzas | Movimientos | Admin | Listar, filtrar, crear, editar, eliminar | Movimientos, tipos de movimiento | `GET /api/v1/finances/movement-types`, `GET /api/v1/finances/movements`, `POST /api/v1/finances/movements`, `PUT /api/v1/finances/movements/{id}`, `DELETE /api/v1/finances/movements/{id}` |
| Finanzas | Prestamos | Admin | Listar, crear, editar, eliminar, registrar pagos | Prestamos, duenos, pagos | `GET /api/v1/loans`, `POST /api/v1/loans`, `PUT /api/v1/loans/{id}`, `DELETE /api/v1/loans/{id}`, `POST /api/v1/loans/{id}/payments` |
| Finanzas | Duenos de prestamo | Admin | Listar, crear, editar | Duenos de prestamo | `GET /api/v1/loanowners`, `POST /api/v1/loanowners`, `PUT /api/v1/loanowners/{id}` |
| Configuracion | Agencias de envio | Admin | Listar, crear, editar y definir si recauda contra entrega | Agencias de envio, incluido `canCollectCashOnDelivery` | `GET /api/v1/deliveryagencies`, `POST /api/v1/deliveryagencies`, `PUT /api/v1/deliveryagencies/{id}` |
| Configuracion | Terminales de pago | Admin | Listar, crear, editar | Terminales POS | `GET /api/v1/paymentterminals`, `POST /api/v1/paymentterminals`, `PUT /api/v1/paymentterminals/{id}` |
| Configuracion | Categorias de gasto | Admin | Listar, crear, editar | Categorias de gasto | `GET /api/v1/expensecategories`, `POST /api/v1/expensecategories`, `PUT /api/v1/expensecategories/{id}` |

Al crear o editar una orden no enviar `salePrice`. En `POST /api/v1/orders/{orderId}/receipts`, enviar `salePrice` por variante en la primera recepción; en recepciones posteriores es opcional y, si se omite, conserva el precio vigente. `PATCH /api/v1/orders/{orderId}/receipts/{receiptId}` también permite corregir el flete, los pesos y el `salePrice` de cada variante recibida; si se omite el precio de una variante, conserva el precio vigente. Las ventas ya registradas mantienen su precio histórico.

El listado de órdenes devuelve únicamente el resumen de cada orden. No incluye `products` ni `purchaseShortages`; consultar `GET /api/v1/orders/{id}` para obtener productos, variantes y faltantes.

El detalle `GET /api/v1/orders/{id}` incluye `primaryImageUrl` en cada producto y presentación. Si no existe una imagen principal, el valor es `null`. Una presentación sin imagen usa la imagen general; un producto sin imagen general usa la imagen principal de su primera presentación que tenga una.


## Contratos operativos confirmados

### Tasa de cambio vigente

`GET /api/v1/exchange-rates/current` requiere autenticación con rol `Admin` o `Employee` y devuelve la tasa habilitada con fecha de inicio más reciente:

```json
{
  "storeRate": 37,
  "bankRate": 36.5,
  "startDate": "2026-09-12T00:00:00Z"
}
```

Si no existe una tasa bancaria habilitada, la API responde `404` con `ProblemDetails`. El frontend debe mostrar el detalle del error y no asumir una tasa por defecto.

Los endpoints siguientes ya están implementados y son la base de las pantallas críticas. Todos requieren JWT. `Employee` es el rol técnico de Vendedor.

### Autenticación y usuarios

`POST /api/v1/auth/login` es anónimo y recibe el nombre de usuario, no el correo:

```json
{
  "username": "maria.vendedora",
  "password": "contraseña"
}
```

La respuesta de login incluye `accessToken`, `expiresAtUtc`, `user` y `csrfToken`. El access token vence en 15 minutos; usarlo en `Authorization: Bearer <accessToken>` para los endpoints protegidos. El navegador recibe además dos cookies con duración de un día: `refresh_token` (HttpOnly) y `csrf_token`. El CSRF inicial proviene de esta respuesta. No guardar el access token ni el refresh token en `localStorage` o `sessionStorage`.

Cuando el access token esté por vencer o la API responda `401`, el frontend debe enviar `POST /api/v1/auth/refresh` con `credentials: "include"` y el encabezado `X-CSRF-Token` con el `csrfToken` de la sesión. Refresh rota el valor de `refresh_token` y renueva el vencimiento de ambas cookies. El valor de `csrf_token` se conserva y se devuelve en la respuesta. Si refresh devuelve `401`, borrar el estado local y llevar al usuario a login. Para cerrar sesión, usar `POST /api/v1/auth/logout` con las mismas credenciales y encabezado CSRF.

Una pestaña nueva puede recuperar el CSRF de la sesión mediante `GET /api/v1/auth/csrf` con `credentials: "include"`; el endpoint devuelve el valor existente y no emite cookies. El frontend y la API se despliegan como subdominios del mismo dominio. Las solicitudes de login, refresh, logout y CSRF deben incluir `credentials: "include"`. La API acepta credenciales únicamente desde los orígenes explícitos configurados en `Cors:AdminOrigins`. En producción las cookies host-only usan `SameSite=Lax; Secure`; en desarrollo HTTP usan `SameSite=Lax` sin `Secure`.

El correo sigue siendo un dato del perfil. Al crear un usuario con `POST /api/v1/auth/users`, enviar también `username`, `email`, `password`, `name`, `lastname` y `role`. Las respuestas de usuario incluyen `username`, `email`, `enabled` y `locked`. `locked` indica si la cuenta tiene un bloqueo vigente por intentos fallidos de inicio de sesión; la UI puede ofrecer la acción de desbloquearla con `POST /api/v1/auth/users/{id}/unlock`.

Un administrador puede deshabilitar y rehabilitar una cuenta con `POST /api/v1/auth/users/{id}/disable` y `POST /api/v1/auth/users/{id}/enable`. Una cuenta deshabilitada no puede iniciar sesión y sus tokens emitidos dejan de ser válidos de inmediato. La UI debe pedir confirmación antes de deshabilitarla.

`GET /api/v1/auth/users` devuelve los usuarios para la pantalla administrativa y acepta filtros opcionales combinables:
| Parámetro | Tipo | Comportamiento |
|---|---|---|
| `user` | texto | Búsqueda parcial, sin distinguir mayúsculas, por `username`, nombre, apellido o correo. |
| `role` | texto | Devuelve solo usuarios con ese rol (`Admin` o `Employee`). |
| `enabled` | booleano | `true` devuelve habilitados, `false` deshabilitados; si se omite devuelve ambos estados. |

Ejemplos: `GET /api/v1/auth/users?user=maria`, `GET /api/v1/auth/users?role=Employee&enabled=true`. Con `PUT /api/v1/auth/users/{id}`, un administrador puede cambiar `name`, `lastname`, `email` y opcionalmente `password`; el `username` no cambia. Al cambiar la contraseña, los tokens existentes del usuario se invalidan y deberá iniciar sesión con la nueva contraseña.

### Compras: faltantes confirmados y reembolso de proveedor

`GET /api/v1/orders` devuelve un `PaginatedResult<OrderDTO>` y acepta `page`, `pageSize`, `purchaseDateFrom`, `purchaseDateTo`, `orderStatusId` y `supplierId`. Las fechas filtran por `purchaseDate`; `pageSize` se limita a 100.

Al crear o actualizar una orden, el nombre de cada producto admite hasta 200 caracteres y el nombre opcional de cada presentación hasta 50, después de quitar espacios al inicio y al final. Si se excede un límite, la API devuelve `400` con el detalle del error.

`GET /api/v1/orders/statuses` devuelve el catálogo de estados de orden, ordenado por `id`, para poblar el filtro `orderStatusId` de la UI. Cada elemento tiene `id` y `name`.

`GET /api/v1/orders/{id}/tracking-numbers` acepta `isReceived` opcional: `true` devuelve trackings con `ProductReceiptId` y `false` los pendientes; sin el parámetro devuelve todos.

`GET /api/v1/tracking-numbers` devuelve un `PaginatedResult<OrderTrackingNumberDTO>` con tracking numbers de todas las órdenes. Acepta `page`, `pageSize`, `isReceived`, `trackingNumber`, `shippingCompanyId`, `orderStatusId`, `purchaseDateFrom` y `purchaseDateTo`. La página se limita a 100 elementos.

Los requests de `POST` y `PUT` para tracking solo registran o modifican los datos logísticos del paquete. `weight` y `shippingCost` se envían únicamente dentro de la recepción (`POST /api/v1/orders/{orderId}/receipts`) y se corrigen desde la recepción.

Ambas acciones son exclusivas de Admin. Se ejecutan desde el detalle de la orden; sus respuestas devuelven el `OrderDTO` actualizado, por lo que la UI debe reemplazar el estado local con esa respuesta o recargar `GET /api/v1/orders/{id}`.
| Flujo | Endpoint | Cuándo mostrarlo | Resultado |
|---|---|---|---|
| Cerrar faltantes | `POST /api/v1/orders/{id}/shortages/close` | Hay al menos una variante con `receivedQuantity < quantity`, la orden no está cancelada ni recibida y aún no tiene `purchaseShortages`. | Crea un faltante por cada variante pendiente. Deja la orden en `PendingRefund` si hay pérdida por resolver y en `Received` si no hay pérdida. |
| Reabrir faltantes | `POST /api/v1/orders/{id}/shortages/reopen` | Orden en `PendingRefund` con faltantes y sin reembolso ni pérdida confirmada. | Sin cuerpo. Devuelve 200 con `OrderDTO`, restaura cantidades y costos de los faltantes y elimina sus registros pendientes. La orden vuelve a admitir recepciones normales si quedan unidades por recibir. El inventario se actualiza al registrar la recepción. |
| Registrar reembolso | `POST /api/v1/orders/{id}/supplier-refund` | La orden ya tiene faltantes con pérdida mayor que cero y `supplierRefund` y `supplierRefundDeclinedAt` son `null`. | Registra el único reembolso permitido, crea un ingreso financiero `SupplierRefund` y actualiza la pérdida neta. |
| Marcar sin reembolso | `POST /api/v1/orders/{id}/supplier-refund/decline` | La orden tiene pérdida por faltantes y no tiene reembolso ni resolución previa. | Deja constancia sin crear movimiento financiero y marca los faltantes como `NotRefunded`. |

#### Cerrar faltantes

Este flujo cierra todas las variantes pendientes de la orden. La UI puede mostrar la lista para confirmacion, pero no debe enviarla en el request: la API obtiene las variantes pendientes y calcula las cantidades faltantes.

```json
{
  "closedAt": "2026-07-19T18:00:00Z"
}
```


- `closedAt` es opcional. Para notas generales de la compra, usar `comments` al crear o actualizar la orden.
- La UI no envía la cantidad faltante ni el costo perdido: son valores calculados por el backend.
- Pedir confirmación explícita: la orden queda `Received` y no permite nuevas recepciones normales.
- La pérdida considera únicamente el costo de mercancía faltante. El envío ya asignado se conserva; la UI no debe recalcular costos ni pérdidas.

#### Registrar reembolso del proveedor

Solo puede existir un reembolso por orden. No se distribuye entre los faltantes: el monto se compara con la pérdida total de la orden.

```json
{
  "amountNio": 250,
  "refundedAt": "2026-07-20T15:30:00Z",
  "reference": "CR-001",
  "comments": "Crédito recibido del proveedor"
}
```

- `amountNio` es obligatorio, mayor que cero y no puede superar `totalShortageLossNio`.
- `refundedAt`, `reference` y `comments` son opcionales.
- Si la pérdida total es cero, no se debe mostrar esta acción: no hay monto reembolsable que registrar.

#### Marcar que el proveedor no reembolsará

No enviar un reembolso de monto cero. Cuando el proveedor confirme que no emitirá crédito, usar:

```http
POST /api/v1/orders/{id}/supplier-refund/decline
```

```json
{
  "declinedAt": "2026-07-20T15:30:00Z",
  "comments": "Proveedor confirmó que no emitirá crédito."
}
```

- Ambos campos son opcionales; si no se manda `declinedAt`, el backend usa la fecha/hora actual.
- Esta acción no crea un `SupplierRefund` ni un ingreso financiero.
- Después de marcarla no se puede crear un reembolso monetario para esa orden. Pedir confirmación explícita en la UI.

#### Datos para mostrar en el detalle de orden

`GET /api/v1/orders/{id}` y las respuestas de las dos acciones anteriores incluyen:

```ts
totalShortageLossNio: number
totalSupplierRefundNio: number
netShortageLossNio: number // totalShortageLossNio - totalSupplierRefundNio
supplierRefund: {
  id: number
  financialMovementId: number
  amountNio: number
  refundedAt: string
  reference: string | null
  comments: string | null
} | null
supplierRefundDeclinedAt: string | null
supplierRefundDeclineComments: string | null
purchaseShortages: Array<{
  id: number
  productId: number
  quantity: number
  lossAmountNio: number
  shortageDate: string
  refundStatus: 1 | 2 | 3 | 4
}>
```

Mostrar el resumen `Pérdida total - Reembolso proveedor = Pérdida neta`. El estado de cada faltante se calcula sobre el total de la orden, no por asignación individual de dinero:

- `1` (`PendingRefund`): no hay reembolso.
- `2` (`PartiallyRefunded`): hay reembolso, pero es menor que la pérdida total.
- `3` (`Refunded`): el reembolso es igual a la pérdida total.
- `4` (`NotRefunded`): el proveedor confirmó que no emitirá reembolso.

#### Estado de la orden durante faltantes

- `PartiallyReceived` (`2`): todavía hay unidades pendientes de recibir.
- `PendingRefund` (`5`): se cerraron faltantes con pérdida; ya no se permiten recepciones normales y falta registrar el reembolso o marcar que no habrá.
- `Received` (`3`): se recibió todo o ya se resolvió el reembolso/declinación de los faltantes. Los faltantes de pérdida cero pasan directamente a este estado porque no requieren resolución financiera.

Errores de negocio esperables: orden cancelada o ya recibida, faltantes ya cerrados, lista de variantes pendiente incompleta/duplicada, intento de reembolso sin faltantes, segundo reembolso y monto superior a la pérdida total. Mostrar `ProblemDetails.detail`; no usar textos como condición de lógica.

### Compras: recepción de productos

Usar `POST /api/v1/orders/{orderId}/receipts` para una recepción parcial o completa. Solo Admin puede hacerlo. El formulario debe enviar al menos un producto y puede registrar flete de bodega a Nicaragua de una de estas dos formas:

- Orden con trackings: enviar al menos un elemento en `trackingNumbers`; el costo viene en cada tracking. No enviar `warehouseShippingCostUsd` directo.
- Orden sin trackings: dejar `trackingNumbers` vacío y enviar, si corresponde, `warehouseShippingCostUsd` directo.

```json
{
  "receivedDate": "2026-07-19T18:00:00Z",
  "warehouseShippingCostUsd": 18,
  "comments": "Recepción parcial.",
  "trackingNumbers": [],
  "products": [
    {
      "productId": 30,
      "quantity": 3,
      "weight": 1,
      "isSurplus": false
    }
  ]
}
```

Para una orden con tracking, sustituir el costo directo por elementos como:

```json
{
  "id": 12,
  "weight": 8.5,
  "shippingCostUsd": 24
}
```

- Cada producto requiere `productId` y `quantity > 0`; `weight` es opcional y vale `1` por defecto.
- Para recibir más de la cantidad pendiente, la línea debe enviar `isSurplus: true` y un comentario. Mostrar una confirmación antes de enviarla.
- El backend distribuye el flete de bodega entre los productos de esa recepción según `weight * quantity`; la UI no debe prorratearlo.
La respuesta `OrderReceiptDTO` incluye `id`, `orderId`, `receivedDate`, `warehouseShippingCostUsd`, `warehouseShippingCostNio`, `orderStatusId`, `trackingNumberIds` y, por producto, `productId`, `quantity`, `isSurplus`, `salePrice` y `allocatedWarehouseShippingCostNio`.
- Después de una recepción, recargar el detalle de la orden para mostrar cantidades y costos calculados. Si quedan pendientes que el proveedor ya confirmó que no llegarán, habilitar el flujo de faltantes descrito arriba.

### Clientes: búsqueda

`GET /api/v1/clients` acepta los filtros opcionales `name`, `phoneNumber`, `instagramUser` y `messengerUser`. Busca coincidencias parciales sin distinguir mayúsculas; si se envían varios filtros, devuelve cada cliente que coincida con cualquiera de ellos. Por ejemplo, `GET /api/v1/clients?name=Ana&phoneNumber=8888` encuentra clientes cuyo nombre contenga `Ana` o cuyo teléfono contenga `8888`. Los valores vacíos se ignoran y `page` y `pageSize` controlan la paginación.

### Productos: listado, presentaciones e imágenes

`GET /api/v1/products` y `GET /api/v1/products/{productId}` devuelven un producto por ficha, no una fila por talla. Las variantes vendibles se agrupan en `presentations`; cada presentación representa un color o cualquier otra diferencia visual y contiene sus tallas en `sizes`.

El listado acepta `pageSize` de hasta 200 productos; los valores superiores se ajustan a 200 y el valor predeterminado es 20.

El listado se ordena por código ascendente por defecto. Para orden descendente, usar `GET /api/v1/products?codeDescending=true`; `codeDescending=false` conserva el orden ascendente. El orden se aplica antes de la paginación.

```json
{
  "id": 15,
  "name": "Vestido floral",
  "primaryImageUrl": "https://images.example.com/general.webp",
  "presentations": [
    {
      "id": 31,
      "name": "Azul",
      "sortOrder": 0,
      "primaryImageUrl": "https://images.example.com/azul.webp",
      "sizes": [
        { "id": 101, "sizeName": "S", "availableQuantity": 2, "unitCostNio": 425.75 },
        { "id": 102, "sizeName": "M", "availableQuantity": 1, "unitCostNio": 425.75 }
      ]
    }
  ]
}
```

Cada elemento de `sizes` conserva el `id` de `ProductVariant`, que se usa en precios, ventas, inventario y descuentos. `presentations` puede incluir una presentación sin nombre (`name: null`) cuando el producto no tiene una diferencia visual.

Los filtros `availability`, `code`, `discountCampaignId`, `categoryId`, `subcategoryId` y `sizeId` se aplican a las tallas, pero la paginación continúa contando productos. Una presentación sin tallas después de aplicar filtros no se devuelve.

Para filtrar por varios códigos, repetir el parámetro: `GET /api/v1/products?code=1001&code=1003`. Devuelve productos que coincidan con cualquiera de los códigos y con los demás filtros; los códigos inexistentes se ignoran. Sin `code` se incluyen todos los códigos. Una búsqueda por un solo código sigue usando `?code=1001`.

Para filtrar por variantes, repetir `productVariantIds`: `GET /api/v1/products?productVariantIds=12&productVariantIds=34`. La respuesta incluye solo los productos y las variantes que coincidan con esos IDs y los demás filtros; la paginación y `totalCount` siguen contando productos. Los IDs inexistentes se ignoran. Sin el parámetro no se filtra por ID de variante. El mismo filtro está disponible en la exportación.

### Productos: exportación a Excel

Usar `GET /api/v1/products/export` para descargar el catálogo en formato `.xlsx`. Acepta los mismos filtros del listado (`availability`, `code`, `discountCampaignId`, `categoryId`, `subcategoryId` y `sizeId`), pero ignora `page` y `pageSize` para exportar todos los resultados coincidentes.

El archivo contiene una fila por variante, con producto, código, proveedor, talla, variante, existencias, costo unitario, precio de venta, precio con descuento y campaña aplicada. La respuesta es `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` y debe manejarse en el frontend como descarga de tipo `blob`.

Las acciones de imágenes e historial están disponibles para Admin y Vendedor desde el detalle de producto.
| Flujo | Endpoint | Request / resultado |
|---|---|---|
| Listar imágenes | `GET /api/v1/products/{productId}/images?productPresentationId=31` | Devuelve la colección `ProductImageDTO` ordenada por `sortOrder`. Omitir el query param para imágenes generales. Usar los `id` recibidos para ordenar, seleccionar principal o eliminar. |
| Consultar imagen | `GET /api/v1/products/{productId}/images/{imageId}` | Devuelve `{ id, productPresentationId, thumbnailUrl, webUrl, isPrimary, sortOrder }`; `productPresentationId: null` significa imagen general. |
| Subir imagen | `POST /api/v1/products/{productId}/images?productPresentationId=31` | `multipart/form-data`, campos `file` e `isPrimary` opcional; máximo 4 MB, 6000 px de ancho o alto y 25 millones de píxeles totales. Omitir el query param para una imagen general. Con `isPrimary=true`, la nueva imagen reemplaza la portada del ámbito; si se omite o es `false`, se conserva la actual y la primera imagen del ámbito queda como principal. Devuelve la imagen creada. |
| Ordenar y seleccionar portada | `PUT /api/v1/products/{productId}/images` | `{ "productPresentationId": 31, "primaryImageId": 10, "imageIdsInOrder": [10, 11, 12] }`; el ámbito es general si el id es `null`. Devuelve la colección ordenada de ese ámbito. |
| Eliminar imagen | `DELETE /api/v1/products/{productId}/images/{imageId}` | Devuelve `204`. Pedir confirmación. |
| Historial del producto | `GET /api/v1/products/{productId}/inventory-movements` | Devuelve movimientos de todas las variantes del producto. |
| Historial de variante | `GET /api/v1/products/{productId}/variants/{productVariantId}/inventory-movements` | Devuelve movimientos de una variante. |

El modal usa `GET /api/v1/products/42/inventory-movements?includeVariants=true`. La respuesta incluye el mismo historial y una proyección de todas las presentaciones y tallas, incluso cuando no tienen stock ni movimientos.

```json
{
  "movements": [],
  "presentations": [{
    "id": 7,
    "name": "Coral",
    "sizes": [{ "id": 70, "sizeId": 3, "sizeName": "M" }]
  }]
}
```

En `sizes`, `id` es el ID de variante que coincide con `productVariantId` del movimiento. Sin `includeVariants=true`, las rutas de historial siguen devolviendo el arreglo de movimientos.

Ambos historiales incluyen `availableQuantityAfter`, las unidades que quedaban en Disponible para la variante de esa fila. La API reconstruye el saldo hacia atrás desde la disponibilidad vigente, siguiendo el orden inverso de los movimientos. Por ejemplo, una venta de una unidad puede devolver `{ "productVariantId": 42, "quantity": 1, "availableQuantityAfter": 3 }`. Los filtros de presentación y talla del panel no cambian ese saldo.

Los movimientos pueden incluir referencias de origen en `orderId`, `saleId`, `saleExchangeId`, `saleReturnId`, `productInventoryIssueId` e `inventoryAdjustmentId`. Las referencias ausentes son `null`. Por ejemplo, `{ "saleId": 13934, "saleProductId": 28520, "saleReturnId": 41 }` permite abrir la devolución en la venta original. El acceso a cada pantalla conserva sus permisos.
| Actualizar precio de variante | `PATCH /api/v1/products/{productId}/variants/{productVariantId}/price` | Recibe `{ "salePrice": 750 }`; `salePrice` debe ser mayor que cero. Actualiza solo el precio actual de la variante y devuelve `204 No Content`. Las ventas existentes conservan sus precios históricos. |
| Actualizar precio del producto | `PATCH /api/v1/products/{productId}/price` | Recibe `{ "salePrice": 750 }`; actualiza el precio de todas las variantes del producto y devuelve `204 No Content`. |
| Actualizar precio de presentación | `PATCH /api/v1/products/{productId}/presentations/{productPresentationId}/price` | Recibe `{ "salePrice": 750 }`; actualiza el precio de las variantes de esa presentación y devuelve `204 No Content`. |

Después de subir, ordenar o eliminar, actualizar la colección con la respuesta o recargar el detalle. Usar `thumbnailUrl` en listas y `webUrl` para vista ampliada. La imagen principal de cada presentación se muestra en `presentations[].primaryImageUrl`; si no existe, la API usa la imagen principal general y luego la portada de la primera presentación como fallback del producto.

### Descuentos: campanias

La pantalla de campanias es exclusiva de Admin. Para el listado usar `GET /api/v1/discountcampaigns`, que devuelve un `PaginatedResult<DiscountCampaignSummaryDTO>`.

El detalle y los formularios trabajan con `targets`. Cada regla debe tener exactamente uno de estos destinos:

- `productId`: aplica al producto completo.
- `productPresentationId`: aplica unicamente a esa presentacion. Se identifica por id; el nombre puede ser `null` y no es un identificador confiable.

Ejemplo de campania:

```json
{
  "name": "Rebajas de agosto",
  "startDate": "2026-08-01T00:00:00Z",
  "endDate": "2026-08-31T23:59:59Z",
  "targets": [
    {
      "productId": 101,
      "productPresentationId": null,
      "discountTypeId": 2,
      "discountValue": 20
    },
    {
      "productId": null,
      "productPresentationId": 45,
      "discountTypeId": 3,
      "discountValue": 450
    }
  ]
}
```

Al crear o editar, enviar `targets` con exactamente uno de `productId` o `productPresentationId`. El detalle devuelve para cada regla `id`, `productId`, `productPresentationId`, `productName`, `productCode`, `presentationName`, `discountTypeId`, `discountTypeName` y `discountValue`.

La resolucion de precios prioriza una regla activa de presentacion; si no existe una aplicable, usa la regla activa del producto. No se configuran descuentos por variante.

Para cancelar usar `PATCH /api/v1/discountcampaigns/{id}/cancel`; para reactivar, `PATCH /api/v1/discountcampaigns/{id}/reactivate`. Ambos devuelven `204 No Content`.

#### Importacion de descuentos desde CSV

El frontend puede lee el CSV, convertirlo a JSON y validar las filas antes de guardar. No es necesario enviar el archivo como `multipart/form-data`.

Formato recomendado del CSV:

```csv
productCode,productPresentationId,discountTypeId,discountValue
101,,2,20
102,45,3,450
```

Para validar sin modificar la campania:

```http
POST /api/v1/discountcampaigns/products/validate
```

Request:

```json
{
  "rows": [
    {
      "rowNumber": 2,
      "productCode": 101,
      "productPresentationId": null,
      "discountTypeId": 2,
      "discountValue": 20
    }
  ]
}
```

La respuesta contiene `isValid` y el resultado de cada fila. Las filas validas incluyen los ids y nombres resueltos de producto/presentacion; las invalidas incluyen `errors`. El backend valida el codigo del producto, que la presentacion pertenezca al producto, los tipos/valores y destinos repetidos.

Despues de mostrar el resultado al usuario, guardar con:

```http
POST /api/v1/discountcampaigns/{id}/products/import
```

El endpoint vuelve a validar todo y reemplaza los destinos de la campania en una sola operacion. Si alguna fila es invalida, no modifica la campania y devuelve `400 ProblemDetails`; si todo es valido, devuelve `204 No Content`.

### Finanzas: catalogo de tipos de movimiento

Antes de crear o filtrar movimientos financieros, cargar `GET /api/v1/finances/movement-types`. Devuelve una lista de `{ id, name }`; la UI debe usar estos ids y nombres, no hardcodear tipos. Los movimientos automáticos —por ejemplo `SupplierRefund` o `WarehouseShippingPayment`— se muestran en el listado financiero, pero no deben crearse manualmente desde la pantalla de movimientos.

#### Movimientos manuales

La pantalla de movimientos puede crear, editar y eliminar únicamente estos tipos:

- `Expense`: gasto operativo. Siempre usa dirección `Out` y requiere `expenseCategoryId`.
- `OwnerInvestment`: inversión adicional del dueño en el negocio. Siempre usa dirección `In`.
- `OwnerWithdrawal`: retiro del dueño. Siempre usa dirección `Out`.
- `Adjustment`: ajuste manual. Requiere indicar explícitamente `movementDirectionId` como `In` o `Out`.

Los movimientos manuales se registran con `POST /api/v1/finances/movements`, se editan con `PUT /api/v1/finances/movements/{id}` y se eliminan con `DELETE /api/v1/finances/movements/{id}`. El request usa estos campos:

```json
{
  "description": "Compra de empaques",
  "movementDate": "2026-10-11T00:00:00Z",
  "financialMovementTypeId": 4,
  "movementDirectionId": null,
  "expenseCategoryId": 2,
  "amount": 2500.00,
  "comments": "Bolsas y cajas"
}
```

Los valores `4` y `2` del ejemplo son ilustrativos. `financialMovementTypeId` debe obtenerse desde `GET /api/v1/finances/movement-types`; no asumir que los ids serán siempre los mismos. `movementDirectionId` se envía únicamente para `Adjustment`, y `expenseCategoryId` únicamente para `Expense`. El monto debe ser mayor que cero, la descripción es obligatoria y la fecha/comentarios son opcionales. El backend asigna la tasa de cambio vigente al registrar el movimiento.

No crear manualmente desde esta pantalla `SalePayment`, `SupplierPayment`, `SupplierRefund`, `CustomerRefund`, `LoanReceived`, `LoanPayment`, `WarehouseShippingPayment` ni `DeliveryAgencyReconciliation`. Estos movimientos se generan o actualizan desde pagos de ventas, compras, reembolsos, préstamos, recepciones y conciliaciones. El frontend puede mostrarlos en el listado, pero no debe ofrecerlos como opciones de creación, edición o eliminación manual.

Los préstamos tienen su propio flujo: `POST /api/v1/loans` registra el préstamo y crea `LoanReceived`; `POST /api/v1/loans/{id}/payments` registra un pago y crea `LoanPayment`. No simular esos movimientos usando `POST /api/v1/finances/movements`.

Para `Expense`, cargar también `GET /api/v1/expensecategories` y mostrar las categorías disponibles. Para inversiones, retiros y ajustes no se debe mostrar selector de categoría de gasto.


### Ventas, pagos y envíos

El listado devuelve `latestDeliveryStatusId` y `latestDeliveryStatusName`, tomados del envío más reciente; ambos son `null` si la venta no tiene envíos.

Para seleccionar la ubicación de un envío, consultar `GET /api/v1/municipalities`. Cada elemento devuelve `id`, `name`, `departmentId` y `departmentName`; la lista está ordenada por nombre. Se puede filtrar por departamento con `GET /api/v1/municipalities?departmentId={departmentId}`. El endpoint requiere JWT con rol Admin o Vendedor (`Employee`). En el request de creación del envío, enviar el `id` del municipio seleccionado como `municipalityId`.

Ejemplo de respuesta:

```json
[
  {
    "id": 1,
    "name": "Managua",
    "departmentId": 1,
    "departmentName": "Managua"
  }
]
```

| Flujo | Endpoint | Rol | Resultado |
|---|---|---|---|
| Listar / abrir venta | `GET /api/v1/sales`, `GET /api/v1/sales/{id}` | Admin, Vendedor | El listado acepta `productCode` (código exacto de un producto vendido), `clientName`, `clientPhone`, `clientInstagramUser` y `clientMessengerUser` (coincidencias parciales). También acepta `deliveryStatusId` y lo compara con el estado del envío más reciente. La consulta individual incluye productos, pagos, prendas en selección, `deliveries` y `totalShippingChargedToClient`, suma del envío cobrado al cliente en todos los envíos no cancelados. |
| Listar envíos | `GET /api/v1/sales/deliveries` | Admin, Vendedor | Paginado con `page` y `pageSize` (20 por defecto, máximo 100). El filtro `date` (`YYYY-MM-DD`) compara la fecha programada `deliveryDate`. Otros filtros opcionales: `deliveryStatusId`, `deliveryAgencyId`, `clientName`, `clientPhone`, `clientInstagramUser` y `clientMessengerUser`; los filtros de cliente buscan coincidencias parciales sin distinguir mayúsculas. |
| Crear venta o reserva | `POST /api/v1/sales` | Admin, Vendedor | Devuelve `201` y el id. Para una reserva confirmada enviar `saleStatusId: 2` (`Reserved`). |
| Registrar abono o pago | `POST /api/v1/sales/{id}/payment-movements` | Admin, Vendedor | Devuelve `201` y el id. El backend calcula el total y estado de pago. |
| Crear envío | `POST /api/v1/sales/{id}/deliveries` | Admin, Vendedor | Acepta `deliveryDate` (`YYYY-MM-DD`), también en `delivery` al crear la venta. Si se omite, usa la fecha de la venta en Managua. Devuelve `201` y el id; deja la venta `ReadyForDelivery` y reserva productos si estaba `Pending`. |
| Editar envío | `PATCH /api/v1/sales/{id}/deliveries/{deliveryId}` | Admin, Vendedor | Actualiza los campos enviados, incluida `deliveryDate`, si el envío está pendiente. Devuelve `204`. |
| Despachar | `POST /api/v1/sales/{id}/deliveries/{deliveryId}/send` | Admin, Vendedor | Cambia el envío a `Sent` y mueve la reserva fuera de inventario. |
| Confirmar retiro en tienda | `POST /api/v1/sales/{id}/complete-store-pickup` | Admin, Vendedor | Completa una venta pagada sin envío activo ni prendas en selección pendientes; conserva el canal de venta y actualiza el inventario. Devuelve `204`; recargar el detalle de la venta. |
| Confirmar entrega, finalizar o registrar falla | `.../delivered-pending-selection`, `.../complete`, `.../fail` | Admin, Vendedor | Aplican las validaciones de pago y selección de cada transición. |
| Cancelar envío | `.../cancel` | Admin | Cancelar solo está permitido para envíos pendientes sin conciliación. Antes de llamar a `.../cancel`, pedir confirmación e indicar el reembolso de envío que se registrará; confirmar únicamente después de devolver el dinero al cliente. El backend registra automáticamente el reembolso pendiente y cancela en una sola transacción; `amountToCollect`, `shippingChargedToClient` y `shippingPaidToAgency` pasan a `0`. Puede quedar pendiente un reembolso separado de productos. La API rechaza pagos en tarjeta o USD que mezclan envío y productos porque actualmente no admiten reembolsos parciales. |
| Conciliar envíos de agencia | `GET /api/v1/deliveryagencyreconciliations/pending-deliveries`, `GET /api/v1/deliveryagencyreconciliations/pending-post-sale-deliveries`, `POST /api/v1/deliveryagencyreconciliations` | Admin | Ambos GET aceptan `deliveryAgencyId` opcional. El POST recibe envíos normales en `deliveries` y envíos postventa de devoluciones o cambios en `postSaleDeliveries`. Para ambos tipos, enviar `shippingPaidToAgency` con el monto real que cobra la agencia en la conciliación. Para un cambio, registrar también la cobranza y cubrir todo `amountToCollect`. |
| Editar prendas de una venta | `PUT /api/v1/sales/{id}/products` | Admin, Vendedor | Disponible para ventas pendientes, reservadas o listas para entrega. Antes del despacho, `selectionTargets` puede indicar el total activo deseado por variante (`productId`, `quantity`) para guardar prendas nuevas directamente en selección junto con la edición. Si se envía `selectionTargets`, enviar también la `selectionVersion` obtenida del detalle de venta. Una versión desactualizada devuelve `409` y requiere recargar el detalle. |
| Corregir datos generales o cancelar venta | `PATCH /api/v1/sales/{id}`, `POST /api/v1/sales/{id}/cancel` | Admin | Mostrar estas acciones solo a Admin. |

Para filtrar por **Fecha del envío**, cada registro de `GET /api/v1/deliveryagencyreconciliations/pending-deliveries?deliveryAgencyId=1` incluye `deliveryDate` en formato `YYYY-MM-DD`. Ejemplo parcial de un registro: `{"saleDeliveryId":7,"deliveryDate":"2026-12-18","createdAt":"2026-12-17T16:00:00Z"}`. En posventa, el filtro sigue usando el día de creación en Managua.


Cada agencia expone `canCollectCashOnDelivery`, y la UI debe usar este valor en lugar de decidir por el nombre de la agencia:

- Si es `true`, la agencia puede transportar una venta sin pago completo. El backend devuelve en `delivery.amountToCollect` la suma pendiente de productos y del envío; la UI debe mostrar ese valor como la instrucción de cobro. La agencia debe recaudar el saldo completo para entregar y conciliar el pedido. Si la clienta no paga todo, no se registra un cobro parcial y el envío se marca `Failed`.
- Si es `false`, la agencia no recauda dinero de la clienta. El envío puede crearse pendiente antes del pago para registrar productos y envío en un solo movimiento. Tanto los productos como `shippingChargedToClient` deben estar completamente pagados antes de ejecutar `send`. En este caso `delivery.amountToCollect` es `0`.

Para agencias sin cobro contra entrega, `send` y `complete` también aceptan un saldo pendiente combinado de productos y envío de hasta C$0.50 cuando los componentes pendientes tienen pagos netos en dólares. La diferencia negativa de conversión registrada en esos pagos cuenta dentro del mismo margen. Los montos aplicados y los movimientos financieros no se modifican: el detalle puede mostrar el saldo tolerado y, si corresponde a productos, la venta puede seguir apareciendo parcialmente pagada.

Al crear o editar una agencia, el formulario de configuración debe permitir definir `canCollectCashOnDelivery`. Al despachar un envío, conviene explicar la restricción y deshabilitar preventivamente la acción cuando el detalle de la venta muestre un saldo incompatible; el backend continúa siendo la fuente de verdad y validará nuevamente la operación.

En la conciliación COD, cada entrega puede registrar `amountCollectedNio`, `amountCollectedUsd`, `changeGivenNio` y `collectionExchangeRate`; una agencia sí puede reportar NIO y USD juntos. Si se recibieron dólares, se acepta una diferencia de hasta ±C$0.50 entre el saldo y el neto convertido y redondeado a 2 decimales. El pago aplica el saldo completo como `grossAmount` y guarda la diferencia como `exchangeDifferenceNio`; conserva las monedas originales y se vincula a `deliveryAgencyReconciliationId`. La liquidación refleja los montos realmente recibidos con su propia tasa. Esta tolerancia también aplica a la cobranza de cambios postventa. Los pagos registrados directamente continúan usando una sola moneda por movimiento.

Para crear una venta, `productVariants` y `selectionProducts` son listas distintas. Cada elemento de `productVariants` requiere `productId`, `quantity`, `discountAmount` y `discountSourceId`. `selectionProducts` solo se admite para canales destinados a envío: debe estar vacío cuando `saleChannelId` sea `1` (`InStoreSale`). El pago inicial es opcional en `paymentMovements`; cada pago requiere `paymentMethodId`, `productAmount` y `shippingAmount`.

También se puede incluir un objeto `delivery` opcional en la creación de una venta por envío, con los mismos campos que `POST /api/v1/sales/{id}/deliveries`. En ese caso los pagos iniciales pueden incluir `shippingAmount`; el backend los vincula al nuevo envío, por lo que no se debe enviar `saleDeliveryId`. La creación de la venta, la reserva, el envío y los pagos es atómica. Si se omite `delivery`, el envío se crea después y los pagos iniciales no pueden cubrirlo. El endpoint sigue devolviendo el ID de la venta; consultar `GET /api/v1/sales/{id}` para obtener el ID del envío.

```json
{
  "saleChannelId": 2,
  "productVariants": [{ "productId": 12450, "quantity": 1, "discountSourceId": 1, "discountAmount": 0 }],
  "delivery": { "code": "C01", "municipalityId": 1, "deliveryAgencyId": 3, "shippingChargedToClient": 200 },
  "paymentMovements": [{ "paymentMethodId": 2, "productAmount": 950, "shippingAmount": 200 }]
}
```

Cada movimiento de pago aplica `productAmount` y `shippingAmount` a la deuda de la venta siempre en córdobas. Los campos de moneda recibida son independientes:

- `amountReceivedNio`: monto recibido en córdobas.
- `amountReceivedUsd`: monto recibido en dólares.
- `changeGivenNio`: cambio entregado en córdobas.
- `exchangeRate`: tasa aplicada, obligatoria cuando `amountReceivedUsd > 0` y omitida para pagos en córdobas.

Un movimiento solo puede recibir una moneda. Si la clienta combina córdobas y dólares, enviar dos movimientos de pago. Para compatibilidad, si se omiten ambos montos recibidos, el backend asume que se recibió exactamente `productAmount + shippingAmount` en córdobas.

Ejemplo de venta de C$800 pagada con dólares:

```json
{
  "paymentMethodId": 1,
  "productAmount": 800.00,
  "shippingAmount": 0,
  "amountReceivedUsd": 21.85,
  "changeGivenNio": 0,
  "exchangeRate": 36.62
}
```

La UI debe calcular el monto sugerido en USD con redondeo hacia arriba a dos decimales: `ceil(saldoNio / exchangeRate * 100) / 100`. El backend sigue considerando aplicados C$800 exactos y guarda la diferencia de conversión; en el ejemplo devuelve `exchangeDifferenceNio: 0.15`, sin dejar la venta parcialmente pagada ni marcarla para reembolso.

El movimiento financiero sí refleja el efectivo convertido realmente recibido: en este ejemplo registra C$800.15. De esta manera el saldo financiero incluye la diferencia de cambio, aunque el saldo comercial de la venta permanezca exactamente en C$800.

Si la clienta entrega una denominación mayor, enviar el monto físico completo y el cambio en córdobas. Ejemplo para recibir $22 y entregar C$5.64 de cambio:

```json
{
  "paymentMethodId": 1,
  "productAmount": 800.00,
  "shippingAmount": 0,
  "amountReceivedUsd": 22.00,
  "changeGivenNio": 5.64,
  "exchangeRate": 36.62
}
```

Los pagos en USD se admiten con `paymentMethodId: 1` (`Cash`) y `paymentMethodId: 2` (`Transfer`). No se admiten con `paymentMethodId: 3` (`Card`), porque el POS procesa únicamente córdobas. La UI debe solicitar y mostrar la tasa utilizada antes de confirmar; esa tasa queda congelada en el pago. El backend normaliza los montos recibidos y el cambio a 2 decimales, y la tasa a 4 decimales. Luego redondea el total convertido a 2 decimales y deriva `exchangeDifferenceNio` comparando ese total monetario con el monto aplicado. También rechaza montos en ambas monedas dentro del mismo movimiento, tasas ausentes o inválidas y diferencias mayores a C$0.50 después de restar el cambio.

En recepcion de compras, la UI debe bloquear cantidades mayores a lo pendiente salvo que el usuario marque explícitamente la línea como sobrante. Para sobrantes enviar `isSurplus: true`; el comentario general de la recepción es opcional y sirve si se desea documentar el caso. No pedir comentario por línea. Conviene mostrar confirmacion visual porque esa acción puede dejar `receivedQuantity` mayor que `quantity`.

`PUT /api/v1/sales/{id}/products` recibe la composición final completa. Cada línea existente que se desee conservar debe incluir su `saleProductId`, obtenido de `GET /api/v1/sales/{id}`; omitir una línea existente la elimina y enviar una línea sin `saleProductId` agrega un producto nuevo. El backend conserva los precios y costos congelados de las líneas identificadas y mueve inventario únicamente por la diferencia de cantidad.

La cantidad de una línea sigue representando lo vendido originalmente aun cuando parte haya sido devuelta. Al reemplazar productos, el backend excluye automáticamente del compromiso de inventario las unidades ya recibidas por devoluciones o cambios; el frontend no debe restarlas del `quantity` enviado.

`shippingAmount` mayor que cero exige `saleDeliveryId`; primero debe existir el envío. Para pago con tarjeta (`paymentMethodId: 3`) también es obligatorio `paymentTerminalId`; en efectivo o transferencia no debe enviarse terminal. La respuesta de detalle expone el total calculado y, por movimiento, `grossAmount`, `amountReceivedNio`, `amountReceivedUsd`, `changeGivenNio`, `exchangeRate` y `exchangeDifferenceNio`; la UI no debe recalcular los valores persistidos.

Un pago en USD no se puede editar. Para corregirlo, la UI debe solicitar su reembolso completo y registrar un pago nuevo; los reembolsos parciales continúan disponibles únicamente para pagos que no fueron recibidos en USD. El request del reembolso puede omitir `paymentMethodId`, `productAmount` y `shippingAmount`, o enviarlos con los mismos valores del pago original; cualquier valor distinto se rechaza.

En pagos en córdobas, un `PATCH` que solo cambia datos no monetarios, como `movementDate`, conserva `amountReceivedNio` y `changeGivenNio`. Si el pago tiene cambio registrado, el backend no permite modificar su monto aplicado ni su método de pago; se debe reembolsar y registrar un pago nuevo para no alterar el efectivo histórico de caja.

Una reserva con pago no usa `ProductHold`: es una venta con `saleStatusId: 2` (`Reserved`). Permanece activa hasta que el negocio la cancele. `selectionHolds` representa únicamente prendas enviadas para prueba, talla o selección.

Para mostrar existencias, considerar que `Reserved` y `ReadyForDelivery` usan `reservedQuantity`; `SentForDelivery` ya está fuera del inventario activo. Un envío fallido devuelve a reservado solamente las unidades que todavía continúan fuera. La API rechazará esta transición si hay una devolución pendiente de recepción física o un cambio solicitado pendiente de entrega física; la UI debe resolver o cancelar primero esa operación.

### Ventas: postventa, selección, cambios y devoluciones

Admin y Vendedor pueden consultar el historial, agregar prendas a selección, crear cambios y registrar su entrega y recepción física. Estas operaciones conservan la venta original y sus líneas históricas: no se deben simular editando cantidades de `saleProducts`.
| Flujo | Endpoint | Rol | Resultado de UI esperado |
|---|---|---|---|
| Enviar productos a selección | `POST /api/v1/sales/{id}/selection-holds` | Admin o Vendedor (`Employee`) | Solo para ventas con canal distinto de `InStoreSale`; crea los holds y deja las prendas fuera de disponibilidad mientras estén activas. |
| Pasar una prenda de venta a selección | `POST /api/v1/sales/{id}/products/{saleProductId}/move-to-selection` | Admin, Vendedor | Envía `quantity` y `expectedQuantity` (cantidad actual de la línea). Disponible antes del despacho. Recalcula los totales y conserva los pagos. Devuelve `204`. |
| Resolver selección | `POST /api/v1/sales/{id}/selection-holds/{holdId}/resolve` | Admin | Registra la decisión de la clienta; las prendas no elegidas regresan a disponibilidad. |
| Revertir resolución de selección | `POST /api/v1/sales/{id}/selection-holds/{holdId}/undo-resolution` | Admin | Reabre el hold y devuelve la prenda a no disponible. Solo antes de completar o cancelar la venta; puede rechazarse si hay otros movimientos de inventario, pagos incompatibles o devoluciones/cambios que referencian la línea de venta. Devuelve `204`; recargar el detalle de la venta. |
| Marcar selección devuelta | `POST /api/v1/sales/{id}/selection-holds/{holdId}/return` | Admin | Devuelve la prenda de selección no comprada al flujo de inventario. |
| Consultar / crear cambio | `GET`, `POST /api/v1/sales/{id}/exchanges` | Admin, Vendedor | El cambio conserva retorno y salida como ítems independientes de la venta. El backend guarda el precio con el descuento de campaña vigente al crear el cambio, con la misma prioridad por presentación que el catálogo. El saldo se conserva cuando la campaña vence. Si un cambio por agencia deja saldo a favor de la clienta, la API devuelve 400 antes de reservar. Si las existencias cambian durante la operación, devuelve 409. |
| Liquidar saldo de cambio en tienda | `POST /api/v1/sales/{id}/exchanges/{exchangeId}/settlement` | Admin | Una liquidación cubre el saldo completo según el signo de `balanceToCollect`: positivo cobra a la clienta, negativo reembolsa. `tenders` admite varias líneas en NIO y combinar efectivo, tarjeta o transferencia; deben sumar `abs(balanceToCollect)`. Tarjeta requiere terminal habilitada. Solo aplica a cambios sin envío por agencia después del `handover`; no modifica los pagos de la venta original. |
| Entrega física del cambio | `POST /api/v1/sales/{id}/exchanges/{exchangeId}/handover` | Admin, Vendedor | La agencia entrega reemplazos y recibe retornos. |
| Confirmar retorno de cambio | `POST /api/v1/sales/{id}/exchanges/{exchangeId}/return-items/{returnItemId}/received` | Admin, Vendedor | Confirma llegada física del artículo retornado. |
| Corregir prenda entregada | `POST /api/v1/sales/{id}/exchanges/{exchangeId}/outbound-items/{itemId}/correct` | Admin | Envía `{"expectedProductId":123,"replacementProductId":456,"originalEffectiveUnitPrice":650,"priceReference":"Comprobante 21","originalUnitCost":375,"costReference":"Recepción 4","reason":"Código registrado por error"}`, con IDs de variante. La línea debe estar entregada y el cambio completado. El administrador verifica el precio efectivo original de la sustituta con un comprobante o registro del cambio e indica esa referencia. El precio verificado debe coincidir con el precio unitario guardado. También se debe indicar el costo unitario verificado a la fecha del cambio y la referencia que lo acredita. El motivo y las referencias deben caber en el texto de auditoría de 500 caracteres. Se requieren existencias para toda la cantidad. Responde 204 y conserva la recepción y liquidación. Ajusta existencias y costo, y registra dos movimientos vinculados a la línea. Recarga el detalle del cambio. |
| Cancelar cambio | `POST /api/v1/sales/{id}/exchanges/{exchangeId}/cancel` | Admin | Disponible solo mientras la regla de negocio permita cancelar el proceso. |
| Consultar / crear devolución | `GET`, `POST /api/v1/sales/{id}/returns` | Consulta: Admin, Vendedor. Crear: Admin | Crea una devolución parcial o total sin editar la venta histórica. |
| Recoger devolución por agencia | `POST /api/v1/sales/{id}/returns/{returnId}/pickup` | Admin | Registra recogida y ejecuta el reembolso. |
| Recibir devolución en local | `POST /api/v1/sales/{id}/returns/{returnId}/receive` | Admin | Recibe físicamente, reintegra inventario o abre incidencia por daño, y ejecuta el reembolso. |
| Cancelar devolución | `POST /api/v1/sales/{id}/returns/{returnId}/cancel` | Admin | Solo antes de recogida o recepción. |
| Reembolsar pago registrado | `POST /api/v1/sales/{id}/payment-movements/{paymentMovementId}/refunds` | Admin | Crea el movimiento de reembolso ligado al pago original. |

Reglas de presentación:

- Un cambio o devolución no crea una venta nueva ni modifica el historial de pagos de la venta original.
- Para una devolución, el backend calcula el reembolso; la UI debe mostrar el resultado y no recalcularlo. El envío original no se reembolsa; el costo de retorno puede descontarse según el flujo elegido.
- Una devolución por agencia permanece fuera de inventario después de `pickup` hasta su recepción física. Para una devolución local, `receive` hace recepción y reembolso en el mismo paso.
- Un cambio registra el saldo como `balanceToCollect`; mostrarlo como monto calculado por backend. La creación reserva las prendas de salida y `handover` registra el intercambio físico.
- `GET /api/v1/sales/{id}/exchanges` incluye `settlement` cuando un cambio local ya fue liquidado, con dirección, monto, fecha y líneas de pago.
- Estas transiciones devuelven `204` cuando completan; después recargar `GET /api/v1/sales/{id}` y, cuando aplique, `GET .../exchanges` o `GET .../returns`.
- Para payloads y campos específicos, consultar [cambios](use-cases/exchange-products-after-sale.md), [devoluciones](use-cases/return-products-after-sale.md) y [selección](use-cases/send-products-for-selection.md).

### Incidencias de inventario
| Flujo | Endpoint | Rol | Resultado |
|---|---|---|---|
| Listar / consultar | `GET /api/v1/product-inventory-issues`, `GET /api/v1/product-inventory-issues/{id}` | Admin, Vendedor | Filtros: codigo de producto (`productCode`), tipo y estado. |
| Abrir incidencia | `POST /api/v1/product-inventory-issues` | Admin | Devuelve `201` y el id; mueve la cantidad de disponible a no disponible. |
| Resolver | `PATCH /api/v1/product-inventory-issues/{id}/resolution` | Admin | Devuelve la incidencia resuelta. |
| Cancelar incidencia abierta | `DELETE /api/v1/product-inventory-issues/{id}` | Admin | La deja en estado `Cancelled` y repone disponibilidad. |

Al crear una incidencia se envían `productId`, `productInventoryIssueTypeId`, `quantity`, `issueDate` opcional y `comments` opcional. Los tipos son `Damaged=1`, `Dirty=2`, `Missing=3`, `UnderReview=4` y `Repairing=5`. Mientras esté `Open=1`, la cantidad queda automáticamente fuera de disponibilidad. Al resolver, usar `ResolvedToAvailable=2`, `Discarded=3`, `ConfirmedLost=4` o `Cancelled=5`.

Para ajustes de inventario, cargar los catalogos con `GET /api/v1/inventory-catalogs/adjustment-reasons` y `GET /api/v1/inventory-catalogs/stock-buckets`. Ambos devuelven `{ id, name }` y evitan hardcodear motivos o buckets en la UI. Para precargar origen/destino segun el motivo seleccionado, usar `GET /api/v1/inventory-catalogs/adjustment-reason-suggestions`; devuelve cada motivo con `description` y `suggestedMovements`, donde cada sugerencia incluye bucket origen, bucket destino y una descripcion corta. Estas sugerencias ayudan a la UI, pero el backend sigue validando la transicion final. Si un motivo viene sin sugerencias, como `PurchaseSurplus`, la UI debe mostrar la descripcion del flujo recomendado en vez de prellenar buckets.

### Ajustes de inventario

Los ajustes de inventario son correcciones administrativas. Solo Admin puede crearlos; Admin y Vendedor pueden consultarlos. No usarlos para ventas, envios, devoluciones, cambios, incidencias de inventario, recepciones normales de compra ni sobrantes de compra.

Endpoints:
| Flujo | Endpoint | Rol | Resultado |
|---|---|---|---|
| Listar ajustes | `GET /api/v1/inventory-adjustments` | Admin, Vendedor | Devuelve paginado con items de ajuste y movimientos ligados. |
| Consultar ajuste | `GET /api/v1/inventory-adjustments/{id}` | Admin, Vendedor | Devuelve el ajuste completo. |
| Crear ajuste | `POST /api/v1/inventory-adjustments` | Admin | Devuelve `201` y el id creado. |
| Motivos | `GET /api/v1/inventory-catalogs/adjustment-reasons` | Admin, Vendedor | Devuelve `{ id, name }`. |
| Buckets | `GET /api/v1/inventory-catalogs/stock-buckets` | Admin, Vendedor | Devuelve `{ id, name }`. |
| Sugerencias | `GET /api/v1/inventory-catalogs/adjustment-reason-suggestions` | Admin, Vendedor | Devuelve motivos con `description` y transiciones sugeridas. |

Filtros del listado:

```http
GET /api/v1/inventory-adjustments?page=1&pageSize=20&productId=123&inventoryAdjustmentReasonId=5&fromStockBucketId=2&toStockBucketId=5&adjustmentDateFrom=2026-07-01&adjustmentDateTo=2026-07-31
```

Todos los filtros son opcionales. `pageSize` se normaliza a máximo `100`.

Respuesta paginada:

```json
{
  "items": [
    {
      "id": 12,
      "inventoryAdjustmentReasonId": 5,
      "inventoryAdjustmentReasonName": "LostItem",
      "adjustmentDate": "2026-07-19T18:00:00Z",
      "reference": "CONTEO-JULIO-2026",
      "comments": "Conteo fisico de cierre.",
      "createdAt": "2026-07-19T18:05:00Z",
      "updatedAt": null,
      "items": [
        {
          "id": 33,
          "productId": 123,
          "productId": 45,
          "productName": "Vestido floral",
          "productCode": 10045,
          "sizeId": 2,
          "sizeName": "M",
          "variant": "Rojo",
          "fromStockBucketId": 2,
          "fromStockBucketName": "Available",
          "toStockBucketId": 5,
          "toStockBucketName": "OutOfInventory",
          "quantity": 1,
          "inventoryMovementId": 880,
          "comments": "No aparecio en conteo."
        }
      ]
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

Payload de creacion:

```json
{
  "inventoryAdjustmentReasonId": 5,
  "adjustmentDate": "2026-07-19T18:00:00Z",
  "reference": "CONTEO-JULIO-2026",
  "comments": "Conteo fisico de cierre.",
  "items": [
    {
      "productId": 123,
      "fromStockBucketId": 2,
      "toStockBucketId": 5,
      "quantity": 1,
      "comments": "No aparecio en conteo."
    }
  ]
}
```

Campos:

- `inventoryAdjustmentReasonId`: obligatorio. Usar el catalogo de motivos.
- `adjustmentDate`: opcional. Si no se envia, el backend usa fecha/hora actual.
- `reference`: opcional. Folio corto o identificador buscable, por ejemplo `CONTEO-JULIO-2026`, `VENTA-456` o `ORDEN-123`.
- `comments`: opcional. Explicacion general del ajuste.
- `items`: obligatorio, al menos un item.
- `items[].productId`: variante afectada.
- `items[].fromStockBucketId` y `items[].toStockBucketId`: origen/destino. Deben ser distintos y pertenecer al catalogo de buckets.
- `items[].quantity`: entero mayor que cero.
- `items[].comments`: opcional. Explicacion especifica de esa variante; si existe, se copia al movimiento de inventario de ese item.

Uso recomendado de sugerencias:

1. Cargar motivos, buckets y sugerencias al abrir la pantalla.
2. Al seleccionar motivo, buscar el registro de `adjustment-reason-suggestions` con el mismo `inventoryAdjustmentReasonId`.
3. Mostrar `description` como ayuda contextual.
4. Si `suggestedMovements` tiene una opcion, prellenar origen/destino y permitir editar si el Admin lo confirma.
5. Si tiene varias opciones, mostrar cards/radio buttons con cada `description`.
6. Si no tiene opciones, no prellenar buckets; mostrar la descripcion del flujo recomendado.
7. Antes de enviar, mostrar resumen: producto, origen, destino, cantidad, motivo, referencia y comentarios.

Ejemplos por motivo:
| Motivo | Uso UI recomendado | Movimiento comun |
|---|---|---|
| `ManualCorrection` | Conteo fisico o revision que no pertenece a otro flujo. | `Available -> Unavailable`, `Unavailable -> Available`, `Available -> OutOfInventory` o `OutOfInventory -> Available`. |
| `ProductCodeMixUp` | Cruce de codigo entre variantes. Pedir dos lineas: reponer variante incorrecta y sacar variante correcta. | Incorrecta: `OutOfInventory -> Available`; correcta: `Available -> OutOfInventory`. |
| `PurchaseSurplus` | No crear ajuste manual. Mostrar mensaje para usar recepcion de compra con `isSurplus: true`. | Sin sugerencia automatica. |
| `PurchaseShortage` | Faltante detectado despues de haber recibido inventario. | `Available -> OutOfInventory`. |
| `LostItem` | Baja por perdida/no encontrada. | `Available -> OutOfInventory`. |
| `FoundItem` | Producto encontrado despues de baja. | `OutOfInventory -> Available`. |
| `Donation` | Salida no comercial de producto disponible. | `Available -> OutOfInventory`. |
| `Other` | Caso excepcional. Pedir comentario mas explicito. | Depende del caso. |

Errores esperados para mostrar en UI:
| Caso | Status | Mensaje típico en `detail` |
|---|---:|---|
| Sin sesion | 401 | No autorizado. |
| Vendedor intentando crear ajuste | 403 | Falta de permiso. |
| Motivo invalido | 400 | `El motivo de ajuste de inventario no es válido.` |
| Motivo inexistente | 404 | `El motivo de ajuste de inventario con id 'X' no existe.` |
| Sin items | 400 | `Debe enviar al menos un item de ajuste.` |
| Variante obligatoria | 400 | `La variante del item de ajuste es obligatoria.` |
| Variante inexistente | 404 | `La variante con id 'X' no existe.` |
| Cantidad invalida | 400 | `La cantidad de cada item de ajuste debe ser mayor que cero.` |
| Buckets invalidos | 400 | `Los buckets del item de ajuste no son válidos.` |
| Buckets iguales | 400 | `El bucket origen y destino del item de ajuste deben ser distintos.` |
| Items duplicados | 400 | `No puede enviar items duplicados para la misma variante y transición de inventario.` |
| Transicion no permitida | 400 | `La transición de inventario 'X -> Y' no está permitida.` |
| Stock insuficiente | 400 | `La variante con id 'X' no tiene suficiente inventario disponible/reservado/no disponible.` |
| Sobrante de compra como ajuste | 400 | `Los sobrantes de compra deben registrarse desde la recepción de compras marcando la línea como sobrante.` |

La UI debe mostrar `ProblemDetails.detail` cuando venga disponible y no depender de textos exactos para controlar flujo. Los textos anteriores sirven como guia de mensajes, no como contrato de branching.

### Errores y estados que debe manejar la UI

- Un `400` devuelve `ProblemDetails`: usar `title` y `detail` para el mensaje, no asumir un texto fijo. Suele indicar regla de negocio: saldo insuficiente, envío inválido o monto incorrecto.
- Un `404` indica que el id enviado no existe o ya no pertenece al recurso indicado. Un `401`/`403` implica sesión expirada o falta de permiso.
- Tras cualquier `POST`, `PATCH` o transición, recargar `GET /api/v1/sales/{id}` o actualizar con su resultado. Así la interfaz refleja los estados que calcula el backend.
- Swagger ya muestra los resúmenes, DTOs y respuestas principales de estos endpoints en desarrollo mediante `/swagger`.

## Pendiente que no bloquea estas pantallas

No existe todavía una ruta específica para cancelar una sola línea de venta. Por ahora, el frontend no debe mostrar esa acción; puede usar cancelación completa de venta o los flujos administrativos de devolución/cambio cuando correspondan.

## Reglas que el frontend debe respetar

- La UI no debe calcular reglas criticas de negocio como totales finales, stock disponible, prorrateos de descuento, comisiones o estados finales. Debe mostrar lo que devuelve el backend.
- El frontend puede hacer validaciones rapidas de formulario, pero el backend sigue siendo la fuente de verdad.
- Las acciones destructivas o sensibles deben pedir confirmacion visual: cancelar venta, eliminar movimiento financiero, desbloquear o deshabilitar usuario, bloquear cliente, descartar producto.
- El vendedor debe ver solo acciones operativas necesarias para vender, reservar, cobrar y entregar.
- El admin debe poder ver y gestionar configuraciones, finanzas y catalogos.
- Las pantallas de venta y reserva deben dejar claro el estado del producto: disponible, reservado, vendido, no disponible o pendiente de recepcion.

## Decisiones tomadas

- El frontend inicial sera solo administrativo.
- Los roles iniciales son Admin y Vendedor.
- En la API actual, el rol tecnico `Employee` representa al Vendedor. No se debe asumir que un
  Vendedor puede usar cualquier endpoint autenticado: cada modulo y accion se valida en el backend.
- El Vendedor puede consultar productos, inventario e incidencias; consultar categorias, subcategorias
  y tallas para filtrar el catalogo; crear y editar clientes; consultar agencias de envio y terminales
  de pago; y consultar o crear ventas, pagos y entregas. Puede crear envios (`ReadyForDelivery`) y
  marcar como enviados los envios pendientes (`Sent`). Un descuento manual se aplica como parte de
  la creacion de una venta.
- El Vendedor no puede crear ni actualizar catalogos, compras, configuracion, campanas de descuento,
  finanzas, incidencias de inventario, ni bloquear clientes. Las correcciones, cancelaciones,
  devoluciones, reembolsos, cambios y transiciones posteriores a `Sent` de una venta son exclusivas
  de Admin.
- Las ventas en local no admiten prendas para seleccion. La UI debe ocultar `selectionProducts` y las
  acciones de `selection-holds` cuando el canal sea `InStoreSale`, y no debe permitir cambiar a local
  una venta que ya tenga historial de seleccion.
- Una venta con pago parcial no se entrega a la clienta. Una agencia con `canCollectCashOnDelivery: true`
  puede transportar el pedido, pero solo se completa cuando recauda el total pendiente; de lo contrario
  el envio se marca fallido, sin cobro parcial. Una agencia con `canCollectCashOnDelivery: false` exige
  los productos pagados antes de crear el envio y tambien el costo de envio pagado antes de despacharlo.
- Admin conserva acceso completo a todos los modulos.
- La tienda publica para clientas, si se construye, ira en otro proyecto.
- El mapa de pantallas puede empezar en este backend como handoff y moverse al repo frontend cuando exista.

## Pendientes para iniciar React

- Confirmar stack: Vite + React, TypeScript, router, libreria UI y manejo de estado.
- Definir si se usara Tailwind/shadcn, MUI u otra libreria.
- Definir permisos exactos por rol.
- Confirmar endpoints faltantes para ventas, reservas e inventario operativo.
- Crear `Pretty-Woman_Frontend_Admin`.
- Mover o copiar este documento a `Pretty-Woman_Frontend_Admin/Docs/product/admin-screen-map.md`.
- Definir layout base: sidebar, topbar, area de contenido, tablas, formularios y modales.

## Contrato del dashboard

- `GET /api/v1/dashboard/summary`
- Requiere JWT de Admin o Vendedor (`Employee`).
- Query opcional: `fromDate` y `toDate` en formato `YYYY-MM-DD`. Ambas fechas son inclusivas y, si se omiten, el período es el día actual en hora de Nicaragua.
- Devuelve ventas no canceladas, cobros registrados, reservas activas creadas en el período, entregas creadas en el período e incidencias de inventario abiertas registradas en el período. `payments.collectedNio` y cada elemento de `payments.byPaymentMethod` representan el monto financiero realmente recibido (`netReceivedAmount + exchangeDifferenceNio`), mientras el saldo pendiente de ventas continúa calculándose con el monto aplicado (`grossAmount`).
- El bloque `financial` solo se devuelve a Admin e incluye ingresos, egresos y balance del período. El frontend de Vendedor no debe depender de ese campo.
- Las listas `payments.byPaymentMethod` y `operations.deliveriesByStatus` pueden estar vacías; el frontend debe representarlas como cero, no como error.

## Resumen por día o mes

- `GET /api/v1/dashboard/period?date=2026-07-20&monthly=false` requiere JWT de Admin. Sin fecha usa el día actual en Nicaragua. Con `monthly=true` toma el mes calendario de la fecha solicitada.
- `salesNio` y `salesByChannel` usan la fecha de venta y excluyen las ventas canceladas. `grossProfitNio` usa el cálculo del Excel, incluyendo los ajustes que corresponden al período.
- `shipmentsByAgency` incluye envíos de venta por fecha de envío y envíos postventa por fecha de recogida o, si falta, de registro. Excluye envíos pendientes y cancelados.
- `month` es nulo para el día. En el mes incluye el total y el desglose de gastos, los cambios por fecha de finalización, las devoluciones por fecha de recepción y los envíos del período con estado fallido.
- El histórico se descarga desde `GET /api/v1/finances/monthly-summary/export?fromYear=2025&toYear=2026`.

Ejemplo de respuesta diaria:

```json
{
  "salesNio": 1250,
  "grossProfitNio": 600,
  "salesCount": 2,
  "shipmentCount": 1,
  "salesByChannel": [{ "name": "Tienda física", "count": 2, "amountNio": 1250 }],
  "shipmentsByAgency": [{ "name": "Yaqui", "count": 1 }],
  "month": null
}
```

## Contrato del resumen financiero mensual

- `GET /api/v1/finances/monthly-summary` requiere JWT de Admin.
- Query opcional: `fromYear` y `toYear`, inclusivos. Se puede enviar solo uno; sin `toYear`, el período termina en el año actual de Nicaragua. Si no se envía ninguno, incluye los años con datos hasta el año actual. `fromYear > toYear` devuelve HTTP 400.
- Cada año incluye los 12 meses, aun si alguno no tiene movimientos. El mes es numérico (`1`–`12`); el frontend debe mostrar su nombre localizado. `grandTotal` agrega los años seleccionados y su porcentaje se calcula sobre los totales, no como promedio de porcentajes mensuales.
- Todos los montos están en NIO. `incomeNio` suma ventas no canceladas, resta reembolsos por su fecha efectiva y agrega el neto de cambios completados. `grossProfitNio` considera la ganancia de venta, el ajuste de devoluciones recibidas y el margen de prendas salientes en cambios completados. `expensesNio` suma movimientos de tipo `Expense` y el costo congelado de incidencias resueltas como `ConfirmedLost` o `Discarded`, en el mes de resolución.
- Las comisiones e impuestos de pagos con tarjeta reducen los ingresos y la ganancia bruta en el mes del cobro. Al anular el pago completo, esos importes se reintegran en el mes del reembolso; esto también afecta la utilidad. Se excluyen los movimientos de ventas canceladas.
- El margen de envíos de cambios se incluye en `grossProfitNio` en el mes de conciliación. Se calcula por envío como cobro a la clienta menos pago a la agencia y aparece en el Excel como **Conciliación de envíos de cambios**.
- `utilityNio = grossProfitNio - expensesNio`; `utilityPercentage = utilityNio / incomeNio * 100`, redondeado a dos decimales, o cero si el ingreso es cero. Los meses se asignan según la hora local de Nicaragua.
- Si el período no contiene datos, `years` es una lista vacía y `grandTotal` contiene ceros.

Ejemplo abreviado (la respuesta real incluye los 12 objetos de mes por cada año):

```json
{
  "fromYear": 2025,
  "toYear": 2026,
  "years": [
    {
      "year": 2026,
      "months": [
        {
          "month": 1,
          "incomeNio": 125000.00,
          "grossProfitNio": 51000.00,
          "expensesNio": 12000.00,
          "utilityNio": 39000.00,
          "utilityPercentage": 31.20
        }
      ],
      "incomeNio": 125000.00,
      "grossProfitNio": 51000.00,
      "expensesNio": 12000.00,
      "utilityNio": 39000.00,
      "utilityPercentage": 31.20
    }
  ],
  "grandTotal": {
    "incomeNio": 125000.00,
    "grossProfitNio": 51000.00,
    "expensesNio": 12000.00,
    "utilityNio": 39000.00,
    "utilityPercentage": 31.20
  }
}
```

## Catálogo público

El catálogo se publica como un sitio estático separado. Su API usa rutas anónimas bajo `/api/v1/catalog` y contratos que omiten los costos y el inventario comprometido. Las rutas administrativas conservan su autorización.

- `GET /api/v1/catalog/filters` devuelve categorías con subcategorías y tallas que tienen al menos una variante de una prenda publicada con existencias disponibles. Solo incluye grupos de tallas con opciones disponibles. Incluye `discountsEndDate` (fecha ISO 8601 en UTC o `null`). Cuando hay campañas vigentes que reducen el precio de variantes disponibles de prendas publicadas, devuelve la fecha de fin más lejana. Por ejemplo, `"discountsEndDate": "2026-11-30T23:00:00Z"`.
- `GET /api/v1/catalog/products?sizeId=1&onSale=true&sort=priceAsc&page=1` devuelve `items`, `totalCount`, `page` y `pageSize`. Los precios de cada prenda incluyen `originalPrice` y `finalPrice`, ambos en córdobas. El orden predeterminado es código descendente.
- Para seleccionar varias opciones, repetir `categoryIds`, `subcategoryIds` o `sizeIds` por cada valor. Ejemplo `GET /api/v1/catalog/products?categoryIds=2&categoryIds=3&subcategoryIds=5&subcategoryIds=8&sizeIds=1&sizeIds=4`. El catálogo acepta cualquiera de los valores de cada grupo y exige coincidencia en todos los grupos activos. Las claves individuales `categoryId`, `subcategoryId` y `sizeId` siguen disponibles. Si se envían ambas formas para un grupo, tiene prioridad la clave plural.
- Con `matchAnyCategory=true`, el catálogo admite una categoría completa junto con subcategorías de otras categorías. Por ejemplo, `GET /api/v1/catalog/products?categoryIds=2&subcategoryIds=8&matchAnyCategory=true`. Talla y descuento se aplican a todas las coincidencias.
- Los elementos de `colors` del listado público incluyen `sizes` con las tallas disponibles de esa presentación que coinciden con los filtros. Por ejemplo, `"sizes": ["S", "M"]`. También incluyen `hexCode` cuando la presentación tiene un color asignado. En Inventario, `GET /api/v1/products/colors` lista los colores disponibles y `PATCH /api/v1/products/{productId}/presentations/{presentationId}/color` asigna uno con `{"colorId":1}`. La propiedad `colorId` es obligatoria. Enviar `{"colorId":null}` quita la asignación.

- `GET /api/v1/catalog/products/{id}` devuelve las fotos generales y las de presentaciones con stock. Las variantes incluyen `maxQuantity`, incluso cuando es cero, para verificar el carrito. Una prenda existente sin stock devuelve `soldOut: true`.
- `POST /api/v1/catalog/selections` recibe el encabezado `Idempotency-Key` con un UUID y un cuerpo como `{"items":[{"variantId":123,"quantity":2}]}`. Devuelve `id` y `expiresAt`. Si la cantidad solicitada supera la disponibilidad, responde 409 con `unavailable` e indica las unidades disponibles por variante. Para una selección nueva, las variantes de productos sin publicar se reportan con cero unidades disponibles. Con `?revalidateExisting=true`, una clave existente solo devuelve su enlace si todas las variantes conservan la disponibilidad solicitada y el precio del enlace. Un cambio de precio devuelve 409 con `keyConflict`. Una selección vencida devuelve el mismo conflicto mientras su fila exista. Al borrarla en la limpieza semanal, su clave de idempotencia queda libre. Un reintento con esa clave se procesa como una solicitud nueva y puede generar otro ID si las prendas siguen disponibles. La consulta no reserva inventario.
- `GET /api/v1/catalog/selections/{id}` devuelve las líneas originales y los datos vigentes de precio y disponibilidad. El enlace tiene una vigencia de 30 días. Una selección vencida responde HTTP 410 mientras su fila exista. Después de la limpieza semanal, el mismo ID responde HTTP 404, igual que un ID desconocido. El catálogo público ya presenta un mensaje para ambas respuestas.
- `/compartir/prendas/{id}` y `/compartir/selecciones/{id}` entregan metadatos Open Graph y continúan al catálogo. `Catalog__Origin` define el destino y el origen CORS de producción.
- Si el Worker sirve las vistas previas bajo el dominio del catálogo, los encabezados autenticados de IP forman parte del contrato entre el Worker y la API. [Configuración del proxy de vistas previas](deployment/railway.md#vistas-previas-detrás-de-cloudflare-workers)


### Filtrar productos por color

El listado administrativo y la descarga de Excel aceptan `colorIds` repetido. Los IDs vienen de `GET /api/v1/products/colors`.

```http
GET /api/v1/products?page=1&pageSize=40&colorIds=1&colorIds=7&sizeId=3&availability=1
GET /api/v1/products/export?colorIds=1&colorIds=7&sizeId=3&availability=1
```

El listado conserva la respuesta `200 OK` con `items`, `page`, `pageSize` y `totalCount`. Por ejemplo, si solo coincide un producto, devuelve `totalCount: 1` y en `items[0].presentations` aparecen solo sus presentaciones con `colorId: 1` o `colorId: 7` que cumplen talla y disponibilidad en la misma variante. El Excel aplica la misma selección de colores y devuelve un archivo XLSX. Omitir `colorIds` incluye las presentaciones sin color asignado.

### Crear o editar un color compartido

`GET /api/v1/products/colors` devuelve un arreglo ordenado por nombre, por ejemplo `[{"id":1,"name":"Marfil","hexCode":"#FFFFF0"}]`.

`PUT /api/v1/products/colors/1` requiere el rol Admin. Envía ambos campos, incluso al modificar solo uno.

```json
{"name":"Marfil cálido","hexCode":"#FFF8E7"}
```

`POST /api/v1/products/colors` también requiere Admin y recibe el mismo cuerpo. Crea un color disponible para asignar a una presentación.

La respuesta devuelve el color guardado con un ID generado al crear. La creación responde `201 Created` y la edición `200 OK`.

```json
{"id":1,"name":"Marfil cálido","hexCode":"#FFF8E7"}
```

La API recorta los espacios exteriores y convierte el hexadecimal a mayúsculas. Devuelve `400` si el nombre está vacío, supera 50 caracteres o coincide con otro nombre, o si el hexadecimal no tiene el formato `#RRGGBB`. Devuelve `404` si el color no existe y `403` si el usuario autenticado carece de permiso. Las presentaciones conservan su asignación y usan el hexadecimal actualizado. El nombre de cada presentación se administra por separado.

### Publicación de productos

El listado administrativo y el Excel aceptan `isPublishedInCatalog=true` para productos publicados o `isPublishedInCatalog=false` para productos sin publicar. Por ejemplo, `GET /api/v1/products?page=1&isPublishedInCatalog=false` devuelve `200 OK` con el mismo listado paginado y todos los productos en `items` tienen `"isPublishedInCatalog":false`. Para aplicar el filtro al archivo XLSX, usar `GET /api/v1/products/export?isPublishedInCatalog=false`. Omitir el parámetro consulta ambos estados.

Solo Admin puede publicar o retirar productos del catálogo público.

- `PATCH /api/v1/products/120/catalog-publication` actualiza la ficha completa, incluidas todas sus presentaciones.
- `PATCH /api/v1/orders/287/catalog-publication` aplica el mismo estado a cada producto que tenga alguna variante en la orden de compra. Si un producto también pertenece a otra orden, su estado de publicación sigue siendo global.

Ambas rutas requieren un cuerpo JSON como `{"isPublishedInCatalog":true}` para publicar o `{"isPublishedInCatalog":false}` para retirar. Responden HTTP 204 sin cuerpo, HTTP 400 si falta el campo y HTTP 404 si la ficha u orden no existe. Las consultas administrativas de productos incluyen el campo `isPublishedInCatalog`. El listado público sigue requiriendo variantes con stock disponible.

### Nueva colección

#### Consultar el catálogo público

`GET /api/v1/catalog/new-collection` es anónimo y devuelve HTTP 200 con un arreglo en el orden guardado. Devuelve `[]` si ninguna presentación es visible. Acepta los mismos filtros de categorías, subcategorías, tallas y descuentos que `GET /api/v1/catalog/products`. Por ejemplo, `GET /api/v1/catalog/new-collection?sizeId=1&onSale=true&sort=priceAsc`. Sin orden de precio conserva el orden manual.

```json
[
  {
    "id": 120,
    "code": 7938,
    "name": "Vestido midi floral",
    "imageUrl": null,
    "sizes": ["S", "M"],
    "originalPrice": 1100,
    "finalPrice": 990,
    "hasPriceRange": false,
    "colors": [{ "id": 502, "name": "Marfil", "imageUrl": null, "hexCode": "#FFFFF0" }]
  }
]
```

Cada elemento representa una presentación. `id` identifica el producto y `colors[0].id` identifica la presentación. Un producto puede aparecer varias veces. Usa el ID de presentación como clave de la tarjeta y para preseleccionar el color en el detalle. Las tallas y los precios en córdobas corresponden a las variantes disponibles de esa presentación y reflejan las campañas vigentes.

Para aparecer, la presentación debe estar en la colección, pertenecer a un producto publicado y tener al menos una variante con stock disponible. Agotar existencias o retirar la publicación la oculta temporalmente y conserva su posición. Cuando vuelve a cumplir las condiciones, reaparece automáticamente.

#### Gestionar la colección

Las rutas bajo `/api/v1/products/new-collection` requieren una sesión con la política `RequireEmployeeRole`. Para guardar, usa el mecanismo habitual de autenticación y CSRF del panel.

- `GET /api/v1/products/new-collection` devuelve HTTP 200 con toda la selección guardada en su orden, incluidas las presentaciones agotadas o de productos que dejaron de estar publicados.
- `GET /api/v1/products/new-collection?search=7938` devuelve HTTP 200 con hasta 40 presentaciones de productos publicados. La búsqueda admite el código exacto de tienda o una parte del nombre del producto. Puede devolver presentaciones sin stock. Si no hay coincidencias, devuelve `[]`.

Ambas consultas devuelven un arreglo con el mismo formato. Aquí `id` es el ID de la presentación.

```json
[
  { "id": 502, "code": 7938, "productName": "Vestido midi floral", "name": "Marfil", "imageUrl": null },
  { "id": 503, "code": 7938, "productName": "Vestido midi floral", "name": "Blanco", "imageUrl": null }
]
```

`PUT /api/v1/products/new-collection` recibe un arreglo JSON directo con **todos** los IDs de presentación, en el orden deseado.

```http
PUT /api/v1/products/new-collection
Content-Type: application/json

[503, 502]
```

El guardado **reemplaza toda la colección** y responde HTTP 204 sin cuerpo. Si la colección actual es `[503, 502]`, enviar `[504]` quita ambas presentaciones y deja únicamente la 504. Para agregarla al final, envía `[503, 502, 504]`. Envía `[]` para vaciar la colección.

La API devuelve HTTP 400 con `ProblemDetails` si hay IDs duplicados, IDs que no existen o más de 60 presentaciones. El campo `detail` describe la validación.

```json
{
  "detail": "Selecciona hasta 60 presentaciones válidas y sin repetir."
}
```

### Recomendaciones de prendas

El panel genera un enlace público como `/recomendaciones?presentaciones=18,27`. El catálogo consulta `GET /api/v1/catalog/recommendations?presentationIds=18&presentationIds=27` sin autenticación. Se aceptan entre 1 y 60 IDs positivos y únicos. Una selección inválida devuelve HTTP 400.

La respuesta HTTP 200 es un arreglo ordenado según el enlace, con una tarjeta por presentación que sigue publicada y con existencias. Cada tarjeta usa el contrato del catálogo y contiene un único elemento en `colors`. Ejemplo con la presentación 27 agotada:

```json
[{"id":4,"code":7976,"name":"Conjunto","imageUrl":null,"sizes":["S","M"],"originalPrice":850,"finalPrice":850,"hasPriceRange":false,"colors":[{"id":18,"name":"Rosa","imageUrl":null,"hexCode":null,"sizes":["S","M"]}]}]
```

Los precios y las tallas se calculan al abrir el enlace. Si ninguna presentación sigue disponible, devuelve `[]`. El enlace contiene los IDs de las presentaciones y no necesita persistencia ni migración.
