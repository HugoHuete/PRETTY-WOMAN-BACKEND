# Crear orden de compra

## Objetivo

Registrar una compra al proveedor junto con los artículos comprados y sus variantes vendibles.

## Cuándo aplica

- Se hizo una compra nueva a un proveedor.
- La compra incluye uno o varios modelos de ropa.
- Cada modelo puede traer varias tallas y/o variantes.
- La mercadería todavía no ha sido recibida físicamente.

## Tablas involucradas

- `orders`
- `products`
- `products`
- `suppliers`
- `subcategories`
- `sizes`
- `dollar_exchange_rates`

## Flujo esperado

1. Recibir proveedor, moneda de compra, costo de envío del proveedor a la bodega y productos comprados.
2. Crear la orden en estado `Pending`.
3. Crear un `product` por cada modelo/artículo comprado.
4. Generar `products.code` en backend usando el siguiente consecutivo interno.
5. Crear un `product` por cada combinación de talla y variante.
6. Inicializar `received_quantity`, `available_quantity`, `reserved_quantity` y `unavailable_quantity` en `0`.
7. Obtener la tasa de cambio bancaria habilitada para conservar equivalencias históricas entre USD y NIO.
8. Calcular totales de orden a partir de las variantes.
9. Convertir el envío proveedor -> bodega desde USD a NIO y distribuirlo entre las variantes.
10. Guardar la orden y sus productos en la misma operación.

Las presentaciones nuevas reciben el color del catálogo si su nombre coincide con un único color, ignorando mayúsculas y espacios al inicio y al final. En una edición, las presentaciones reutilizadas conservan su color.

## Request esperado

```json
{
  "supplierId": 1,
  "purchaseCurrencyId": 1,
  "supplierShippingCostUsd": 15,
  "comments": "Compra SOHO junio",
  "products": [
    {
      "supplierProductCode": "SOHO25120",
      "name": "Pantalon cargo",
      "subcategoryId": 5,
      "variants": [
        {
          "sizeId": 1,
          "variant": "Azul",
          "quantity": 2,
          "unitCost": 8.5
        },
        {
          "sizeId": 2,
          "variant": "Azul",
          "quantity": 3,
          "unitCost": 8.5
        }
      ]
    }
  ]
}
```

## Campos calculados

La API no debe recibir manualmente:

- `orders.amount_usd`
- `orders.exchange_rate`
- `orders.merchandise_total_nio`
- `orders.received_amount_nio`
- `orders.warehouse_shipping_cost_usd`
- `orders.total_cost_nio`
- `products.merchandise_total_cost_nio`
- `products.allocated_shipping_cost_nio`
- `products.total_cost_nio`
- `products.unit_cost_nio`
- cantidades recibidas, disponibles, reservadas o no disponibles

Estos valores se calculan en backend.

## Reglas de negocio

- Una orden puede crearse sin `products` cuando la lista de productos todavía no está disponible.
- Si se envía un `product`, debe traer al menos una variante `product`.
- No se permiten variantes duplicadas dentro del mismo `product` para la misma talla y variante.
- `purchaseCurrencyId = 1` representa compra en USD.
- `purchaseCurrencyId = 2` representa compra local en NIO.
- El frontend no envía `exchangeRate`; el backend la calcula.
- Para compras en USD, el backend usa `DollarExchangeRates.BankRate` del registro habilitado más reciente.
- Para compras en NIO, el backend usa `BankRate` para calcular la equivalencia histórica en USD.
- `unitCost` se interpreta en la moneda de compra de la orden; el producto conserva `unit_cost_usd` y `unit_cost_nio` calculados para reportes y costos históricos.
- `supplierShippingCostUsd` representa el envío proveedor -> bodega y siempre se envía en dólares.
- El backend convierte `supplierShippingCostUsd` a córdobas usando `orders.exchange_rate` y distribuye ese monto en `products.allocated_shipping_cost_nio`.
- `orders.warehouse_shipping_cost_usd` representa el envío bodega -> Nicaragua; se mantiene en `0` al crear/actualizar la orden y se debe completar desde el flujo de recepción cuando se conozca ese costo.
- `products.code` es un entero, representa el código interno del negocio y lo genera el backend.
- `products.supplier_product_code` es el código del proveedor.
- Al crear una orden no se envía `products[].id`. `products` puede omitirse o enviarse como arreglo vacío si los productos se agregarán después con `PUT /orders/{id}`.
- Al actualizar una orden, enviar `products[].id` cuando se esté corrigiendo un `product` existente para conservar su `code` interno.
- Si se agrega un `product` nuevo durante la actualización, se envía sin `id` y el backend asigna el siguiente `code` disponible.
- El inventario disponible no aumenta al crear la orden.
- El precio de venta no se solicita al crear ni actualizar la orden; inicia en cero y se asigna al recibir la variante.
- El inventario aumenta solamente al recibir productos.

## Errores esperados

- Proveedor inexistente.
- Subcategoría inexistente.
- Talla inexistente.
- Producto sin variantes.
- Variante duplicada para el mismo producto.
- Cantidad menor o igual a cero.
- Moneda de compra inválida.
- Compra en USD sin tasa bancaria habilitada.

## Movimiento financiero

Crear una orden también crea un movimiento financiero de egreso cuando `order.total_cost_nio` es mayor que cero:

```txt
type: SupplierPayment
direction: Out
amount: order.total_cost_nio
order_id: order.id
```

Si la orden se actualiza antes de recibir inventario o cerrar faltantes, el movimiento financiero se crea, actualiza o elimina según el nuevo total. Si la orden queda sin productos ni costos, no debe conservar un movimiento financiero de monto cero.

## Actualizar productos de una orden

Cuando se actualiza una orden que todavía no tiene inventario recibido, faltantes cerrados ni recepciones registradas, el request puede reemplazar sus variantes y corregir datos del modelo comprado.

Para conservar el código interno del negocio, cada `product` existente debe enviarse con su `id`:

```json
{
  "id": 15,
  "supplierProductCode": "SOHO25120-CORREGIDO",
  "name": "Pantalon cargo corregido",
  "subcategoryId": 5,
  "variants": []
}
```

El backend conserva `products.code` para ese `id`. Solo los `products` nuevos, enviados sin `id`, reciben un código consecutivo nuevo.
