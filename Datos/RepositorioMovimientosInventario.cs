using System;
using Microsoft.Data.Sqlite;
using MiPOS.Servicios;

namespace MiPOS.Datos
{
    public class RepositorioMovimientosInventario
    {
        public (bool Exitoso, string Mensaje, string? Folio) RegistrarIngresoMercancia(
            int productoId,
            decimal cantidad,
            decimal costoUnitario,
            int usuarioId,
            string? referenciaDocumento = null,
            string? proveedorNombre = null,
            string? codigoLote = null,
            DateTime? fechaCaducidad = null)
        {
            if (cantidad <= 0)
                return (false, "La cantidad a ingresar debe ser mayor que cero.", null);

            if (costoUnitario < 0)
                return (false, "El costo unitario no puede ser negativo.", null);

            using var conexion = ConexionBD.ObtenerConexion();
            using var transaccion = conexion.BeginTransaction();

            try
            {
                // 1. Evitar duplicados por misma referencia de documento
                if (!string.IsNullOrWhiteSpace(referenciaDocumento))
                {
                    using var cmdRef = conexion.CreateCommand();
                    cmdRef.Transaction = transaccion;
                    cmdRef.CommandText = @"
                        SELECT Folio FROM IngresosMercancia
                        WHERE LOWER(ReferenciaDocumento) = LOWER(@ref)
                        LIMIT 1;";
                    cmdRef.Parameters.AddWithValue("@ref", referenciaDocumento.Trim());
                    var folioExistente = cmdRef.ExecuteScalar() as string;

                    if (!string.IsNullOrWhiteSpace(folioExistente))
                    {
                        transaccion.Rollback();
                        return (false, $"Ingreso duplicado: la referencia '{referenciaDocumento}' ya existe en el folio {folioExistente}.", null);
                    }
                }

                // 2. Evitar doble clic / duplicado inmediato (mismo producto, cantidad y costo en los últimos 2 minutos)
                using var cmdDuplicadoReciente = conexion.CreateCommand();
                cmdDuplicadoReciente.Transaction = transaccion;
                cmdDuplicadoReciente.CommandText = @"
                    SELECT COUNT(*)
                    FROM DetalleIngresoMercancia d
                    INNER JOIN IngresosMercancia i ON i.Id = d.IngresoId
                    WHERE d.ProductoId = @prodId
                      AND ABS(d.Cantidad - @cant) < 0.0001
                      AND ABS(d.CostoUnitario - @costo) < 0.0001
                      AND datetime(i.FechaHora) >= datetime('now', '-2 minutes', 'localtime');";
                cmdDuplicadoReciente.Parameters.AddWithValue("@prodId", productoId);
                cmdDuplicadoReciente.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                cmdDuplicadoReciente.Parameters.AddWithValue("@costo", Convert.ToDouble(costoUnitario));

                long repetidos = (long)cmdDuplicadoReciente.ExecuteScalar()!;
                if (repetidos > 0)
                {
                    transaccion.Rollback();
                    return (false, "Se detectó un ingreso idéntico reciente. Evitando duplicado.", null);
                }

                // 3. Leer estado actual del producto
                using var cmdProd = conexion.CreateCommand();
                cmdProd.Transaction = transaccion;
                cmdProd.CommandText = "SELECT StockActual, CostoPromedio FROM Productos WHERE Id = @id AND Activo = 1;";
                cmdProd.Parameters.AddWithValue("@id", productoId);

                using var lectorProd = cmdProd.ExecuteReader();
                if (!lectorProd.Read())
                {
                    transaccion.Rollback();
                    return (false, "El producto no existe o está inactivo.", null);
                }

                decimal stockAnterior = Convert.ToDecimal(lectorProd.GetDouble(0));
                decimal costoAnterior = Convert.ToDecimal(lectorProd.GetDouble(1));
                lectorProd.Close();

                decimal nuevoStock = stockAnterior + cantidad;
                decimal nuevoCostoPromedio = nuevoStock > 0
                    ? ((stockAnterior * costoAnterior) + (cantidad * costoUnitario)) / nuevoStock
                    : costoUnitario;

                // 4. Generar folio ING-
                string folio = ServicioFolios.GenerarSiguienteFolio("ING", conexion, transaccion);
                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                decimal subtotal = cantidad * costoUnitario;

                using var cmdIngreso = conexion.CreateCommand();
                cmdIngreso.Transaction = transaccion;
                cmdIngreso.CommandText = @"
                    INSERT INTO IngresosMercancia
                        (Folio, ReferenciaDocumento, ProveedorNombre, TotalCosto, UsuarioId, FechaHora)
                    VALUES
                        (@folio, @ref, @prov, @total, @usuarioId, @fecha);
                    SELECT last_insert_rowid();";
                cmdIngreso.Parameters.AddWithValue("@folio", folio);
                cmdIngreso.Parameters.AddWithValue("@ref", string.IsNullOrWhiteSpace(referenciaDocumento) ? DBNull.Value : referenciaDocumento.Trim());
                cmdIngreso.Parameters.AddWithValue("@prov", string.IsNullOrWhiteSpace(proveedorNombre) ? DBNull.Value : proveedorNombre.Trim());
                cmdIngreso.Parameters.AddWithValue("@total", Convert.ToDouble(subtotal));
                cmdIngreso.Parameters.AddWithValue("@usuarioId", usuarioId);
                cmdIngreso.Parameters.AddWithValue("@fecha", ahora);

                long ingresoId = (long)cmdIngreso.ExecuteScalar()!;

                using var cmdDetalle = conexion.CreateCommand();
                cmdDetalle.Transaction = transaccion;
                cmdDetalle.CommandText = @"
                    INSERT INTO DetalleIngresoMercancia
                        (IngresoId, ProductoId, CodigoLote, FechaCaducidad, Cantidad, CostoUnitario, Subtotal)
                    VALUES
                        (@ingresoId, @prodId, @lote, @caducidad, @cant, @costo, @subtotal);";
                cmdDetalle.Parameters.AddWithValue("@ingresoId", ingresoId);
                cmdDetalle.Parameters.AddWithValue("@prodId", productoId);
                cmdDetalle.Parameters.AddWithValue("@lote", string.IsNullOrWhiteSpace(codigoLote) ? DBNull.Value : codigoLote.Trim());
                cmdDetalle.Parameters.AddWithValue("@caducidad", fechaCaducidad.HasValue ? fechaCaducidad.Value.ToString("yyyy-MM-dd") : DBNull.Value);
                cmdDetalle.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                cmdDetalle.Parameters.AddWithValue("@costo", Convert.ToDouble(costoUnitario));
                cmdDetalle.Parameters.AddWithValue("@subtotal", Convert.ToDouble(subtotal));
                cmdDetalle.ExecuteNonQuery();

                // 5. Actualizar producto
                using var cmdActProd = conexion.CreateCommand();
                cmdActProd.Transaction = transaccion;
                cmdActProd.CommandText = @"
                    UPDATE Productos
                    SET StockActual = @stock,
                        CostoPromedio = @costo
                    WHERE Id = @id;";
                cmdActProd.Parameters.AddWithValue("@stock", Convert.ToDouble(nuevoStock));
                cmdActProd.Parameters.AddWithValue("@costo", Convert.ToDouble(nuevoCostoPromedio));
                cmdActProd.Parameters.AddWithValue("@id", productoId);
                cmdActProd.ExecuteNonQuery();

                // 6. Registrar lote si se proporcionó fecha de caducidad o código de lote
                if (fechaCaducidad.HasValue || !string.IsNullOrWhiteSpace(codigoLote))
                {
                    string loteFinal = string.IsNullOrWhiteSpace(codigoLote)
                        ? $"LOTE-{DateTime.Now:yyyyMMdd}"
                        : codigoLote.Trim();
                    string fechaCadStr = (fechaCaducidad ?? DateTime.Today.AddYears(1)).ToString("yyyy-MM-dd");

                    using var cmdLote = conexion.CreateCommand();
                    cmdLote.Transaction = transaccion;
                    cmdLote.CommandText = @"
                        INSERT INTO LotesProducto
                            (ProductoId, CodigoLote, FechaCaducidad, CantidadDisponible, CostoUnitario, FechaIngreso)
                        VALUES
                            (@prodId, @lote, @cad, @cant, @costo, @fecha);";
                    cmdLote.Parameters.AddWithValue("@prodId", productoId);
                    cmdLote.Parameters.AddWithValue("@lote", loteFinal);
                    cmdLote.Parameters.AddWithValue("@cad", fechaCadStr);
                    cmdLote.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                    cmdLote.Parameters.AddWithValue("@costo", Convert.ToDouble(costoUnitario));
                    cmdLote.Parameters.AddWithValue("@fecha", ahora);
                    cmdLote.ExecuteNonQuery();
                }

                transaccion.Commit();
                return (true, $"Ingreso registrado con folio {folio}.", folio);
            }
            catch (Exception ex)
            {
                transaccion.Rollback();
                return (false, $"Error al registrar el ingreso: {ex.Message}", null);
            }
        }

        public (bool Exitoso, string Mensaje, string? Folio) RegistrarMerma(
            int productoId,
            decimal cantidad,
            string motivo,
            int usuarioId,
            int? supervisorId = null,
            int? loteId = null,
            bool requiereReposicionProveedor = false)
        {
            if (cantidad <= 0)
                return (false, "La cantidad de merma debe ser mayor que cero.", null);

            if (string.IsNullOrWhiteSpace(motivo))
                return (false, "Debes indicar el motivo de la merma.", null);

            using var conexion = ConexionBD.ObtenerConexion();
            using var transaccion = conexion.BeginTransaction();

            try
            {
                using var cmdProd = conexion.CreateCommand();
                cmdProd.Transaction = transaccion;
                cmdProd.CommandText = "SELECT StockActual, CostoPromedio FROM Productos WHERE Id = @id AND Activo = 1;";
                cmdProd.Parameters.AddWithValue("@id", productoId);

                using var lector = cmdProd.ExecuteReader();
                if (!lector.Read())
                {
                    transaccion.Rollback();
                    return (false, "Producto no encontrado o inactivo.", null);
                }

                decimal stockActual = Convert.ToDecimal(lector.GetDouble(0));
                decimal costoUnitario = Convert.ToDecimal(lector.GetDouble(1));
                lector.Close();

                if (cantidad > stockActual)
                {
                    transaccion.Rollback();
                    return (false, $"Stock insuficiente para merma. Disponible: {stockActual}.", null);
                }

                if (loteId.HasValue)
                {
                    using var cmdLote = conexion.CreateCommand();
                    cmdLote.Transaction = transaccion;
                    cmdLote.CommandText = "SELECT CantidadDisponible FROM LotesProducto WHERE Id = @loteId AND ProductoId = @prodId;";
                    cmdLote.Parameters.AddWithValue("@loteId", loteId.Value);
                    cmdLote.Parameters.AddWithValue("@prodId", productoId);

                    var objCant = cmdLote.ExecuteScalar();
                    if (objCant == null)
                    {
                        transaccion.Rollback();
                        return (false, "El lote seleccionado no corresponde al producto.", null);
                    }

                    decimal dispLote = Convert.ToDecimal(objCant);
                    if (cantidad > dispLote)
                    {
                        transaccion.Rollback();
                        return (false, $"Cantidad mayor a lo disponible en el lote ({dispLote}).", null);
                    }

                    using var cmdDescLote = conexion.CreateCommand();
                    cmdDescLote.Transaction = transaccion;
                    cmdDescLote.CommandText = "UPDATE LotesProducto SET CantidadDisponible = CantidadDisponible - @cant WHERE Id = @loteId;";
                    cmdDescLote.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                    cmdDescLote.Parameters.AddWithValue("@loteId", loteId.Value);
                    cmdDescLote.ExecuteNonQuery();
                }

                decimal nuevoStock = stockActual - cantidad;
                decimal montoPerdida = cantidad * costoUnitario;
                string folio = ServicioFolios.GenerarSiguienteFolio("MRM", conexion, transaccion);
                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                using var cmdActProd = conexion.CreateCommand();
                cmdActProd.Transaction = transaccion;
                cmdActProd.CommandText = "UPDATE Productos SET StockActual = @stock WHERE Id = @id;";
                cmdActProd.Parameters.AddWithValue("@stock", Convert.ToDouble(nuevoStock));
                cmdActProd.Parameters.AddWithValue("@id", productoId);
                cmdActProd.ExecuteNonQuery();

                using var cmdMerma = conexion.CreateCommand();
                cmdMerma.Transaction = transaccion;
                cmdMerma.CommandText = @"
                    INSERT INTO Mermas
                        (Folio, ProductoId, LoteId, Cantidad, CostoUnitario, MontoPerdida, Motivo,
                         RequiereReposicionProveedor, UsuarioId, SupervisorId, FechaHora)
                    VALUES
                        (@folio, @prodId, @loteId, @cant, @costo, @perdida, @motivo,
                         @reposicion, @usuarioId, @supervisorId, @fecha);";
                cmdMerma.Parameters.AddWithValue("@folio", folio);
                cmdMerma.Parameters.AddWithValue("@prodId", productoId);
                cmdMerma.Parameters.AddWithValue("@loteId", loteId.HasValue ? loteId.Value : DBNull.Value);
                cmdMerma.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                cmdMerma.Parameters.AddWithValue("@costo", Convert.ToDouble(costoUnitario));
                cmdMerma.Parameters.AddWithValue("@perdida", Convert.ToDouble(montoPerdida));
                cmdMerma.Parameters.AddWithValue("@motivo", motivo.Trim());
                cmdMerma.Parameters.AddWithValue("@reposicion", requiereReposicionProveedor ? 1 : 0);
                cmdMerma.Parameters.AddWithValue("@usuarioId", usuarioId);
                cmdMerma.Parameters.AddWithValue("@supervisorId", supervisorId.HasValue ? supervisorId.Value : DBNull.Value);
                cmdMerma.Parameters.AddWithValue("@fecha", ahora);
                cmdMerma.ExecuteNonQuery();

                transaccion.Commit();
                return (true, $"Merma registrada con folio {folio}.", folio);
            }
            catch (Exception ex)
            {
                transaccion.Rollback();
                return (false, $"Error al registrar la merma: {ex.Message}", null);
            }
        }
    }
}