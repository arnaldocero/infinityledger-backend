-- =====================================================================
-- CodeLedger - Fase 5 / Facturas y cartera
-- Agrega al plan de cuentas de la empresa 1 las cuentas de IVA que usan
-- los asientos automáticos de las facturas:
--
--   2 -> 24 -> 2408 -> 240805   IVA generado (ventas)
--                   -> 240810   IVA descontable (compras)
--
-- Solo inserta: no cambia ni borra nada. Las cuentas que ya existan se omiten.
-- =====================================================================

START TRANSACTION;

INSERT INTO plan_cuentas
    (id_empresa, codigo, nombre_cuenta, id_cuenta_padre, nivel,
     tipo_cuenta, naturaleza, es_movimiento, pide_tercero, pide_centro_costo, activo)
SELECT p.id_empresa, '24', 'IMPUESTOS, GRAVÁMENES Y TASAS', p.id_cuenta, 2, 'PASIVO', 'CREDITO', 0, 0, 0, 1
FROM plan_cuentas p
WHERE p.id_empresa = 1 AND p.codigo = '2'
  AND NOT EXISTS (SELECT 1 FROM plan_cuentas x WHERE x.id_empresa = 1 AND x.codigo = '24');

INSERT INTO plan_cuentas
    (id_empresa, codigo, nombre_cuenta, id_cuenta_padre, nivel,
     tipo_cuenta, naturaleza, es_movimiento, pide_tercero, pide_centro_costo, activo)
SELECT p.id_empresa, '2408', 'IMPUESTO SOBRE LAS VENTAS POR PAGAR', p.id_cuenta, 3, 'PASIVO', 'CREDITO', 0, 0, 0, 1
FROM plan_cuentas p
WHERE p.id_empresa = 1 AND p.codigo = '24'
  AND NOT EXISTS (SELECT 1 FROM plan_cuentas x WHERE x.id_empresa = 1 AND x.codigo = '2408');

INSERT INTO plan_cuentas
    (id_empresa, codigo, nombre_cuenta, id_cuenta_padre, nivel,
     tipo_cuenta, naturaleza, es_movimiento, pide_tercero, pide_centro_costo, activo)
SELECT p.id_empresa, n.codigo, n.nombre, p.id_cuenta, 4, 'PASIVO', n.naturaleza, 1, 1, 0, 1
FROM (
    SELECT '240805' AS codigo, 'IVA Generado' AS nombre, 'CREDITO' AS naturaleza UNION ALL
    SELECT '240810',           'IVA Descontable',        'DEBITO'
) AS n
JOIN plan_cuentas p ON p.id_empresa = 1 AND p.codigo = '2408'
WHERE NOT EXISTS (SELECT 1 FROM plan_cuentas x WHERE x.id_empresa = 1 AND x.codigo = n.codigo);

COMMIT;
