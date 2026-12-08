using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Datos
{
    public class RepositorioVentas
    {
        public CorteCaja? ObtenerCorteAbierto(int usuarioId)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, UsuarioId, FechaApertura, MontoInicial, FechaCierre,
                       EfectivoContado, TarjetaContado, TransferenciaContado,
                       TotalEsperadoEfectivo, DiferenciaEfectivo, Estado
                FROM CortesCaja
                WHERE UsuarioId = @usuarioId AND Estado = 'Abierto'
                ORDER BY Id DESC
                LIMIT 1;";
            cmd.Parameters.AddWithValue("@usuarioId", usuarioId);

            using var lector = cmd.ExecuteReader();
            if (!lector.Read())
                return null;

            return new CorteCaja
            {
                Id = lector.GetInt32(0),
                UsuarioId = lector.GetInt32(1),
                FechaApertura = lector.GetString(2),
                MontoInicial = Convert.ToDecimal(lector.GetDouble(3)),
                FechaCierre = lector.IsDBNull(4) ? null : lector.GetString(4),
                EfectivoContado = lector.IsDBNull(5) ? null : Convert.ToDecimal(lector.GetDouble(5)),
                TarjetaContado = lector.IsDBNull(6) ? null : Convert.ToDecimal(lector.GetDouble(6)),
                TransferenciaContado = lector.IsDBNull(7) ? null : Convert.ToDecimal(lector.GetDouble(7)),
                TotalEsperadoEfectivo = lector.IsDBNull(8) ? null : Convert.ToDecimal(lector.GetDouble(8)),
                DiferenciaEfectivo = lector.IsDBNull(9) ? null : Convert.ToDecimal(lector.GetDouble(9)),
                Estado = lector.GetString(10)
            };
        }

        public CorteCaja AbrirCorteCaja(int usuarioId, decimal montoInicial)
        {
            var existente = ObtenerCorteAbierto(usuarioId);
            if (existente != null)
                return existente;

            using var conexion = ConexionBD.ObtenerConexion();
            string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO CortesCaja (UsuarioId, FechaApertura, MontoInicial, Estado)
                VALUES (@usuarioId, @fecha, @montoInicial, 'Abierto');
                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@usuarioId", usuarioId);
            cmd.Parameters.AddWithValue("@fecha", ahora);
            cmd.Parameters.AddWithValue("@montoInicial", Convert.ToDouble(montoInicial));

            long id = (long)cmd.ExecuteScalar()!;
            return new CorteCaja
            {
                Id = (int)id,
                UsuarioId = usuarioId,
                FechaApertura = ahora,
                MontoInicial = montoInicial,
                Estado = "Abierto"
            };
        }

        public (bool Exitoso, string Mensaje, string? Folio, decimal Cambio) RegistrarVenta(
            List<ItemVenta> items,
            List<PagoVenta> pagos,
            int usuarioId,
            decimal descuento = 0)
        {
            if (items == null || items.Count == 0)
                return (false, "No hay productos en la venta.", null, 0);

            if (pagos == null || pagos.Count == 0)
                return (false, "Debes registrar al menos un método de pago.", null, 0);

            decimal subtotal = 0;
            foreach (var item in items)
            {
                if (item.Cantidad <= 0)
                    return (false, $"Cantidad inválida para '{item.Nombre}'.", null, 0);
                subtotal += item.Subtotal;
            }

            decimal total = subtotal - descuento;
            if (total < 0) total = 0;

            decimal totalPagado = 0;
            decimal totalEfectivo = 0;
            foreach (var pago in pagos)
            {
                if (pago.Monto <= 0)
                    return (false, "El monto de cada pago debe ser mayor a cero.", null, 0);
                totalPagado += pago.Monto;
                if (pago.MetodoPago == "Efectivo")
                    totalEfectivo += pago.Monto;
            }

            if (totalPagado < total)
                return (false, $"Monto insuficiente. Faltan {(total - totalPagado):C2}.", null, 0);

            // El cambio solo puede salir del efectivo entregado
            decimal cambio = totalEfectivo > 0 ? Math.Min(totalEfectivo, totalPagado - total) : 0;

            var corte = AbrirCorteCaja(usuarioId, 0);

            using var conexion = ConexionBD.ObtenerConexion();
            using var transaccion = conexion.BeginTransaction();

            try
            {
                // Validar existencias y descontar stock + lotes (FEFO)
                foreach (var item in items)
                {
                    using var cmdStock = conexion.CreateCommand();
                    cmdStock.Transaction = transaccion;
                    cmdStock.CommandText = "SELECT StockActual FROM Productos WHERE Id = @id AND Activo = 1;";
                    cmdStock.Parameters.AddWithValue("@id", item.ProductoId);
                    var objStock = cmdStock.ExecuteScalar();

                    if (objStock == null)
                    {
                        transaccion.Rollback();
                        return (false, $"El producto '{item.Nombre}' no está disponible.", null, 0);
                    }

                    decimal stockActual = Convert.ToDecimal(objStock);
                    if (item.Cantidad > stockActual)
                    {
                        transaccion.Rollback();
                        return (false, $"Stock insuficiente para '{item.Nombre}'. Disponible: {stockActual}.", null, 0);
                    }

                    decimal nuevoStock = stockActual - item.Cantidad;
                    using var cmdActStock = conexion.CreateCommand();
                    cmdActStock.Transaction = transaccion;
                    cmdActStock.CommandText = "UPDATE Productos SET StockActual = @stock WHERE Id = @id;";
                    cmdActStock.Parameters.AddWithValue("@stock", Convert.ToDouble(nuevoStock));
                    cmdActStock.Parameters.AddWithValue("@id", item.ProductoId);
                    cmdActStock.ExecuteNonQuery();

                    // Descontar de lotes por fecha de caducidad más próxima si existen lotes con saldo
                    decimal restantePorDescontar = item.Cantidad;
                    using var cmdLotes = conexion.CreateCommand();
                    cmdLotes.Transaction = transaccion;
                    cmdLotes.CommandText = @"
                        SELECT Id, CantidadDisponible
                        FROM LotesProducto
                        WHERE ProductoId = @prodId AND CantidadDisponible > 0
                        ORDER BY date(FechaCaducidad) ASC, Id ASC;";
                    cmdLotes.Parameters.AddWithValue("@prodId", item.ProductoId);

                    var lotesAActualizar = new List<(int LoteId, decimal NuevoSaldo)>();
                    using (var lectorLotes = cmdLotes.ExecuteReader())
                    {
                        while (lectorLotes.Read() && restantePorDescontar > 0)
                        {
                            int loteId = lectorLotes.GetInt32(0);
                            decimal dispLote = Convert.ToDecimal(lectorLotes.GetDouble(1));
                            decimal aTomar = Math.Min(dispLote, restantePorDescontar);
                            lotesAActualizar.Add((loteId, dispLote - aTomar));
                            restantePorDescontar -= aTomar;
                        }
                    }

                    foreach (var lote in lotesAActualizar)
                    {
                        using var cmdUpdLote = conexion.CreateCommand();
                        cmdUpdLote.Transaction = transaccion;
                        cmdUpdLote.CommandText = "UPDATE LotesProducto SET CantidadDisponible = @saldo WHERE Id = @loteId;";
                        cmdUpdLote.Parameters.AddWithValue("@saldo", Convert.ToDouble(lote.NuevoSaldo));
                        cmdUpdLote.Parameters.AddWithValue("@loteId", lote.LoteId);
                        cmdUpdLote.ExecuteNonQuery();
                    }
                }

                string folio = ServicioFolios.GenerarSiguienteFolio("VTA", conexion, transaccion);
                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                using var cmdVenta = conexion.CreateCommand();
                cmdVenta.Transaction = transaccion;
                cmdVenta.CommandText = @"
                    INSERT INTO Ventas
                        (Folio, CorteId, UsuarioId, Subtotal, Descuento, Total, Cambio, Estado, FechaHora)
                    VALUES
                        (@folio, @corteId, @usuarioId, @subtotal, @descuento, @total, @cambio, 'Completada', @fecha);
                    SELECT last_insert_rowid();";
                cmdVenta.Parameters.AddWithValue("@folio", folio);
                cmdVenta.Parameters.AddWithValue("@corteId", corte.Id);
                cmdVenta.Parameters.AddWithValue("@usuarioId", usuarioId);
                cmdVenta.Parameters.AddWithValue("@subtotal", Convert.ToDouble(subtotal));
                cmdVenta.Parameters.AddWithValue("@descuento", Convert.ToDouble(descuento));
                cmdVenta.Parameters.AddWithValue("@total", Convert.ToDouble(total));
                cmdVenta.Parameters.AddWithValue("@cambio", Convert.ToDouble(cambio));
                cmdVenta.Parameters.AddWithValue("@fecha", ahora);

                long ventaId = (long)cmdVenta.ExecuteScalar()!;

                foreach (var item in items)
                {
                    using var cmdDet = conexion.CreateCommand();
                    cmdDet.Transaction = transaccion;
                    cmdDet.CommandText = @"
                        INSERT INTO DetalleVenta
                            (VentaId, ProductoId, CodigoBarras, NombreProducto, Cantidad, PrecioUnitario, CostoUnitario, Subtotal)
                        VALUES
                            (@ventaId, @prodId, @codigo, @nombre, @cant, @precio, @costo, @subtotal);";
                    cmdDet.Parameters.AddWithValue("@ventaId", ventaId);
                    cmdDet.Parameters.AddWithValue("@prodId", item.ProductoId);
                    cmdDet.Parameters.AddWithValue("@codigo", item.CodigoBarras);
                    cmdDet.Parameters.AddWithValue("@nombre", item.Nombre);
                    cmdDet.Parameters.AddWithValue("@cant", Convert.ToDouble(item.Cantidad));
                    cmdDet.Parameters.AddWithValue("@precio", Convert.ToDouble(item.PrecioUnitario));
                    cmdDet.Parameters.AddWithValue("@costo", Convert.ToDouble(item.CostoUnitario));
                    cmdDet.Parameters.AddWithValue("@subtotal", Convert.ToDouble(item.Subtotal));
                    cmdDet.ExecuteNonQuery();
                }

                foreach (var pago in pagos)
                {
                    using var cmdPago = conexion.CreateCommand();
                    cmdPago.Transaction = transaccion;
                    cmdPago.CommandText = @"
                        INSERT INTO PagosVenta (VentaId, MetodoPago, Monto, Referencia)
                        VALUES (@ventaId, @metodo, @monto, @ref);";
                    cmdPago.Parameters.AddWithValue("@ventaId", ventaId);
                    cmdPago.Parameters.AddWithValue("@metodo", pago.MetodoPago);
                    cmdPago.Parameters.AddWithValue("@monto", Convert.ToDouble(pago.Monto));
                    cmdPago.Parameters.AddWithValue("@ref", string.IsNullOrWhiteSpace(pago.Referencia) ? DBNull.Value : pago.Referencia.Trim());
                    cmdPago.ExecuteNonQuery();
                }

                transaccion.Commit();
                return (true, $"Venta completada — Folio {folio}", folio, cambio);
            }
            catch (Exception ex)
            {
                transaccion.Rollback();
                return (false, $"Error al registrar la venta: {ex.Message}", null, 0);
            }
        }

        public (bool Exitoso, string Mensaje, decimal EsperadoEfectivo, decimal DiferenciaEfectivo) CerrarCorteCaja(
            int corteId,
            decimal efectivoContado,
            decimal tarjetaContado,
            decimal transferenciaContado)
        {
            using var conexion = ConexionBD.ObtenerConexion();

            using var cmdCorte = conexion.CreateCommand();
            cmdCorte.CommandText = "SELECT MontoInicial FROM CortesCaja WHERE Id = @id AND Estado = 'Abierto';";
            cmdCorte.Parameters.AddWithValue("@id", corteId);
            var objInicial = cmdCorte.ExecuteScalar();
            if (objInicial == null)
                return (false, "El corte no existe o ya fue cerrado.", 0, 0);

            decimal montoInicial = Convert.ToDecimal(objInicial);

            // Ventas netas en efectivo de este corte (pagos en efectivo menos cambio entregado)
            using var cmdVentas = conexion.CreateCommand();
            cmdVentas.CommandText = @"
                SELECT
                    IFNULL(SUM(CASE WHEN p.MetodoPago = 'Efectivo' THEN p.Monto ELSE 0 END), 0),
                    IFNULL((SELECT SUM(v2.Cambio) FROM Ventas v2 WHERE v2.CorteId = @corteId AND v2.Estado = 'Completada'), 0)
                FROM PagosVenta p
                INNER JOIN Ventas v ON v.Id = p.VentaId
                WHERE v.CorteId = @corteId AND v.Estado = 'Completada';";
            cmdVentas.Parameters.AddWithValue("@corteId", corteId);

            decimal efectivoEntrado = 0;
            decimal cambioEntregado = 0;
            using (var lector = cmdVentas.ExecuteReader())
            {
                if (lector.Read())
                {
                    efectivoEntrado = Convert.ToDecimal(lector.GetDouble(0));
                    cambioEntregado = Convert.ToDecimal(lector.GetDouble(1));
                }
            }

            decimal esperadoEfectivo = montoInicial + efectivoEntrado - cambioEntregado;
            decimal diferenciaEfectivo = efectivoContado - esperadoEfectivo;
            string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            using var cmdCerrar = conexion.CreateCommand();
            cmdCerrar.CommandText = @"
                UPDATE CortesCaja
                SET FechaCierre = @fechaCierre,
                    EfectivoContado = @efContado,
                    TarjetaContado = @tjContado,
                    TransferenciaContado = @trContado,
                    TotalEsperadoEfectivo = @esperado,
                    DiferenciaEfectivo = @diferencia,
                    Estado = 'Cerrado'
                WHERE Id = @id;";
            cmdCerrar.Parameters.AddWithValue("@fechaCierre", ahora);
            cmdCerrar.Parameters.AddWithValue("@efContado", Convert.ToDouble(efectivoContado));
            cmdCerrar.Parameters.AddWithValue("@tjContado", Convert.ToDouble(tarjetaContado));
            cmdCerrar.Parameters.AddWithValue("@trContado", Convert.ToDouble(transferenciaContado));
            cmdCerrar.Parameters.AddWithValue("@esperado", Convert.ToDouble(esperadoEfectivo));
            cmdCerrar.Parameters.AddWithValue("@diferencia", Convert.ToDouble(diferenciaEfectivo));
            cmdCerrar.Parameters.AddWithValue("@id", corteId);
            cmdCerrar.ExecuteNonQuery();

            return (true, "Corte de caja cerrado correctamente.", esperadoEfectivo, diferenciaEfectivo);
        }
    }
}