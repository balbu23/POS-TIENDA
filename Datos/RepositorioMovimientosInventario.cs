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

        public (bool Exitoso, string Mensaje, decimal Total) RegistrarCompraProveedor(
            int proveedorId,
            string proveedorNombre,
            string folioCompra,
            IReadOnlyList<ItemCompraRecepcion> partidas,
            int usuarioId)
        {
            if (proveedorId <= 0 || string.IsNullOrWhiteSpace(folioCompra))
                return (false, "Selecciona un proveedor e indica el folio de compra.", 0m);
            if (partidas == null || partidas.Count == 0)
                return (false, "No hay artículos capturados en el ticket de compra.", 0m);
            if (partidas.Any(p => p.ProductoId <= 0 || p.Cantidad <= 0m || p.PrecioCompra < 0m))
                return (false, "Todas las partidas deben tener producto, cantidad positiva y costo no negativo.", 0m);

            decimal total = partidas.Sum(p => p.Subtotal);
            if (total <= 0m)
                return (false, "El total de la compra debe ser mayor a cero.", 0m);

            using var conexion = ConexionBD.ObtenerConexion();
            using var transaccion = conexion.BeginTransaction();

            try
            {
                using (var cmdCompraExistente = conexion.CreateCommand())
                {
                    cmdCompraExistente.Transaction = transaccion;
                    cmdCompraExistente.CommandText = @"
                        SELECT COUNT(*)
                        FROM ComprasProveedor
                        WHERE ProveedorId = @proveedorId
                          AND LOWER(FolioCompra) = LOWER(@folio);";
                    cmdCompraExistente.Parameters.AddWithValue("@proveedorId", proveedorId);
                    cmdCompraExistente.Parameters.AddWithValue("@folio", folioCompra.Trim());
                    if (Convert.ToInt64(cmdCompraExistente.ExecuteScalar()) > 0)
                    {
                        transaccion.Rollback();
                        return (false, $"El folio '{folioCompra}' ya está registrado para este proveedor.", 0m);
                    }
                }

                using (var cmdProveedor = conexion.CreateCommand())
                {
                    cmdProveedor.Transaction = transaccion;
                    cmdProveedor.CommandText = "SELECT 1 FROM Proveedores WHERE Id = @id AND Activo = 1;";
                    cmdProveedor.Parameters.AddWithValue("@id", proveedorId);
                    if (cmdProveedor.ExecuteScalar() == null)
                    {
                        transaccion.Rollback();
                        return (false, "El proveedor no existe o está dado de baja.", 0m);
                    }
                }

                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                for (int i = 0; i < partidas.Count; i++)
                {
                    var item = partidas[i];
                    string referencia = $"COMPRA-{proveedorId}-{folioCompra.Trim()}#{i + 1}";

                    using (var cmdRef = conexion.CreateCommand())
                    {
                        cmdRef.Transaction = transaccion;
                        cmdRef.CommandText = @"
                            SELECT 1 FROM IngresosMercancia
                            WHERE LOWER(ReferenciaDocumento) = LOWER(@referencia)
                            LIMIT 1;";
                        cmdRef.Parameters.AddWithValue("@referencia", referencia);
                        if (cmdRef.ExecuteScalar() != null)
                        {
                            transaccion.Rollback();
                            return (false, $"La partida '{referencia}' ya fue ingresada anteriormente.", 0m);
                        }
                    }

                    decimal stockAnterior;
                    decimal costoAnterior;
                    using (var cmdProducto = conexion.CreateCommand())
                    {
                        cmdProducto.Transaction = transaccion;
                        cmdProducto.CommandText = @"
                            SELECT StockActual, CostoPromedio
                            FROM Productos
                            WHERE Id = @id AND Activo = 1;";
                        cmdProducto.Parameters.AddWithValue("@id", item.ProductoId);
                        using var lector = cmdProducto.ExecuteReader();
                        if (!lector.Read())
                        {
                            transaccion.Rollback();
                            return (false, $"El producto '{item.NombreProducto}' no existe o está inactivo.", 0m);
                        }
                        stockAnterior = Convert.ToDecimal(lector.GetDouble(0));
                        costoAnterior = Convert.ToDecimal(lector.GetDouble(1));
                    }

                    decimal nuevoStock = stockAnterior + item.Cantidad;
                    decimal nuevoCosto = nuevoStock > 0m
                        ? ((stockAnterior * costoAnterior) + (item.Cantidad * item.PrecioCompra)) / nuevoStock
                        : item.PrecioCompra;
                    string folioIngreso = ServicioFolios.GenerarSiguienteFolio("ING", conexion, transaccion);

                    long ingresoId;
                    using (var cmdIngreso = conexion.CreateCommand())
                    {
                        cmdIngreso.Transaction = transaccion;
                        cmdIngreso.CommandText = @"
                            INSERT INTO IngresosMercancia
                                (Folio, ReferenciaDocumento, ProveedorNombre, TotalCosto, UsuarioId, FechaHora)
                            VALUES
                                (@folio, @referencia, @proveedor, @total, @usuarioId, @fecha);
                            SELECT last_insert_rowid();";
                        cmdIngreso.Parameters.AddWithValue("@folio", folioIngreso);
                        cmdIngreso.Parameters.AddWithValue("@referencia", referencia);
                        cmdIngreso.Parameters.AddWithValue("@proveedor", proveedorNombre.Trim());
                        cmdIngreso.Parameters.AddWithValue("@total", Convert.ToDouble(item.Subtotal));
                        cmdIngreso.Parameters.AddWithValue("@usuarioId", usuarioId);
                        cmdIngreso.Parameters.AddWithValue("@fecha", ahora);
                        ingresoId = (long)cmdIngreso.ExecuteScalar()!;
                    }

                    using (var cmdDetalle = conexion.CreateCommand())
                    {
                        cmdDetalle.Transaction = transaccion;
                        cmdDetalle.CommandText = @"
                            INSERT INTO DetalleIngresoMercancia
                                (IngresoId, ProductoId, CodigoLote, FechaCaducidad, Cantidad, CostoUnitario, Subtotal)
                            VALUES
                                (@ingresoId, @productoId, @lote, @caducidad, @cantidad, @costo, @subtotal);";
                        cmdDetalle.Parameters.AddWithValue("@ingresoId", ingresoId);
                        cmdDetalle.Parameters.AddWithValue("@productoId", item.ProductoId);
                        cmdDetalle.Parameters.AddWithValue("@lote", string.IsNullOrWhiteSpace(item.CodigoLote) ? DBNull.Value : item.CodigoLote.Trim());
                        cmdDetalle.Parameters.AddWithValue("@caducidad", item.FechaCaducidad.HasValue ? item.FechaCaducidad.Value.ToString("yyyy-MM-dd") : DBNull.Value);
                        cmdDetalle.Parameters.AddWithValue("@cantidad", Convert.ToDouble(item.Cantidad));
                        cmdDetalle.Parameters.AddWithValue("@costo", Convert.ToDouble(item.PrecioCompra));
                        cmdDetalle.Parameters.AddWithValue("@subtotal", Convert.ToDouble(item.Subtotal));
                        cmdDetalle.ExecuteNonQuery();
                    }

                    using (var cmdActualizarProducto = conexion.CreateCommand())
                    {
                        cmdActualizarProducto.Transaction = transaccion;
                        cmdActualizarProducto.CommandText = @"
                            UPDATE Productos
                            SET StockActual = @stock, CostoPromedio = @costo
                            WHERE Id = @id AND Activo = 1;";
                        cmdActualizarProducto.Parameters.AddWithValue("@stock", Convert.ToDouble(nuevoStock));
                        cmdActualizarProducto.Parameters.AddWithValue("@costo", Convert.ToDouble(nuevoCosto));
                        cmdActualizarProducto.Parameters.AddWithValue("@id", item.ProductoId);
                        if (cmdActualizarProducto.ExecuteNonQuery() != 1)
                        {
                            transaccion.Rollback();
                            return (false, $"No se pudo actualizar el inventario de '{item.NombreProducto}'.", 0m);
                        }
                    }

                    if (item.FechaCaducidad.HasValue || !string.IsNullOrWhiteSpace(item.CodigoLote))
                    {
                        using var cmdLote = conexion.CreateCommand();
                        cmdLote.Transaction = transaccion;
                        cmdLote.CommandText = @"
                            INSERT INTO LotesProducto
                                (ProductoId, CodigoLote, FechaCaducidad, CantidadDisponible, CostoUnitario, FechaIngreso)
                            VALUES
                                (@productoId, @lote, @caducidad, @cantidad, @costo, @fecha);";
                        cmdLote.Parameters.AddWithValue("@productoId", item.ProductoId);
                        cmdLote.Parameters.AddWithValue("@lote", string.IsNullOrWhiteSpace(item.CodigoLote)
                            ? $"LOTE-{DateTime.Now:yyyyMMdd}"
                            : item.CodigoLote.Trim());
                        cmdLote.Parameters.AddWithValue("@caducidad", (item.FechaCaducidad ?? DateTime.Today.AddYears(1)).ToString("yyyy-MM-dd"));
                        cmdLote.Parameters.AddWithValue("@cantidad", Convert.ToDouble(item.Cantidad));
                        cmdLote.Parameters.AddWithValue("@costo", Convert.ToDouble(item.PrecioCompra));
                        cmdLote.Parameters.AddWithValue("@fecha", ahora);
                        cmdLote.ExecuteNonQuery();
                    }
                }

                using (var cmdCompra = conexion.CreateCommand())
                {
                    cmdCompra.Transaction = transaccion;
                    cmdCompra.CommandText = @"
                        INSERT INTO ComprasProveedor
                            (ProveedorId, FolioCompra, MontoTotal, SaldoRestante, FechaHora)
                        VALUES
                            (@proveedorId, @folio, @total, @saldo, @fecha);";
                    cmdCompra.Parameters.AddWithValue("@proveedorId", proveedorId);
                    cmdCompra.Parameters.AddWithValue("@folio", folioCompra.Trim());
                    cmdCompra.Parameters.AddWithValue("@total", Convert.ToDouble(total));
                    cmdCompra.Parameters.AddWithValue("@saldo", Convert.ToDouble(total));
                    cmdCompra.Parameters.AddWithValue("@fecha", ahora);
                    cmdCompra.ExecuteNonQuery();
                }

                using (var cmdActualizarProveedor = conexion.CreateCommand())
                {
                    cmdActualizarProveedor.Transaction = transaccion;
                    cmdActualizarProveedor.CommandText = @"
                        UPDATE Proveedores
                        SET SaldoPendiente = SaldoPendiente + @total
                        WHERE Id = @id AND Activo = 1;";
                    cmdActualizarProveedor.Parameters.AddWithValue("@total", Convert.ToDouble(total));
                    cmdActualizarProveedor.Parameters.AddWithValue("@id", proveedorId);
                    if (cmdActualizarProveedor.ExecuteNonQuery() != 1)
                    {
                        transaccion.Rollback();
                        return (false, "No se pudo actualizar el saldo del proveedor.", 0m);
                    }
                }

                transaccion.Commit();
                return (true, "Compra, inventario y saldo del proveedor registrados.", total);
            }
            catch (Exception ex)
            {
                transaccion.Rollback();
                return (false, $"Error al registrar la compra: {ex.Message}", 0m);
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
        public (bool Exitoso, string Mensaje) RevertirStockPorCancelacionCompra(int productoId, decimal cantidad)
        {
            if (cantidad <= 0)
                return (false, "La cantidad a revertir debe ser mayor a cero.");

            using var conexion = ConexionBD.ObtenerConexion();
            using var transaccion = conexion.BeginTransaction();

            try
            {
                using var cmd = conexion.CreateCommand();
                cmd.Transaction = transaccion;
                cmd.CommandText = @"
                    UPDATE Productos
                    SET StockActual = StockActual - @cant
                    WHERE Id = @id AND StockActual >= @cant;";
                cmd.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                cmd.Parameters.AddWithValue("@id", productoId);

                int filas = cmd.ExecuteNonQuery();
                if (filas == 0)
                {
                    using var cmdExiste = conexion.CreateCommand();
                    cmdExiste.Transaction = transaccion;
                    cmdExiste.CommandText = "SELECT StockActual FROM Productos WHERE Id = @id;";
                    cmdExiste.Parameters.AddWithValue("@id", productoId);
                    var stock = cmdExiste.ExecuteScalar();

                    transaccion.Rollback();
                    return stock == null
                        ? (false, "No se encontró el producto para revertir stock.")
                        : (false, $"No se puede revertir la compra: existencias actuales ({Convert.ToDecimal(stock):0.###}) menores a la cantidad del ticket ({cantidad:0.###}).");
                }

                transaccion.Commit();
                return (true, "Stock revertido correctamente.");
            }
            catch (Exception ex)
            {
                transaccion.Rollback();
                return (false, $"Error al revertir stock: {ex.Message}");
            }
        }

        public (bool Exitoso, string Mensaje) RevertirStockPorCancelacionCompra(
            IReadOnlyCollection<(int ProductoId, decimal Cantidad)> partidas,
            int proveedorId,
            string folioCompra,
            decimal totalCompra)
        {
            if (partidas == null || partidas.Count == 0 || partidas.Any(p => p.ProductoId <= 0 || p.Cantidad <= 0)
                || proveedorId <= 0 || string.IsNullOrWhiteSpace(folioCompra) || totalCompra <= 0m)
                return (false, "Las partidas para revertir deben incluir productos y cantidades válidas.");

            using var conexion = ConexionBD.ObtenerConexion();
            using var transaccion = conexion.BeginTransaction();

            try
            {
                foreach (var partida in partidas
                             .GroupBy(p => p.ProductoId)
                             .Select(g => (ProductoId: g.Key, Cantidad: g.Sum(p => p.Cantidad))))
                {
                    using var cmd = conexion.CreateCommand();
                    cmd.Transaction = transaccion;
                    cmd.CommandText = @"
                        UPDATE Productos
                        SET StockActual = StockActual - @cant
                        WHERE Id = @id AND StockActual >= @cant;";
                    cmd.Parameters.AddWithValue("@cant", Convert.ToDouble(partida.Cantidad));
                    cmd.Parameters.AddWithValue("@id", partida.ProductoId);

                    if (cmd.ExecuteNonQuery() == 0)
                    {
                        using var cmdExiste = conexion.CreateCommand();
                        cmdExiste.Transaction = transaccion;
                        cmdExiste.CommandText = "SELECT StockActual FROM Productos WHERE Id = @id;";
                        cmdExiste.Parameters.AddWithValue("@id", partida.ProductoId);
                        var stock = cmdExiste.ExecuteScalar();

                        transaccion.Rollback();
                        return stock == null
                            ? (false, $"No se encontró el producto {partida.ProductoId} para revertir stock.")
                            : (false, $"No se puede cancelar el ticket: existencias actuales ({Convert.ToDecimal(stock):0.###}) menores a la cantidad comprada ({partida.Cantidad:0.###}).");
                    }
                }

                long? compraId = null;
                decimal saldoCompra = 0m;
                bool saldoCompraInvalido = false;
                using (var cmdCompra = conexion.CreateCommand())
                {
                    cmdCompra.Transaction = transaccion;
                    cmdCompra.CommandText = @"
                        SELECT Id, MontoTotal, SaldoRestante
                        FROM ComprasProveedor
                        WHERE ProveedorId = @proveedorId
                          AND LOWER(FolioCompra) = LOWER(@folio)
                        LIMIT 1;";
                    cmdCompra.Parameters.AddWithValue("@proveedorId", proveedorId);
                    cmdCompra.Parameters.AddWithValue("@folio", folioCompra.Trim());
                    using var lector = cmdCompra.ExecuteReader();
                    if (lector.Read())
                    {
                        compraId = lector.GetInt64(0);
                        decimal montoTotal = Convert.ToDecimal(lector.GetDouble(1));
                        saldoCompra = Convert.ToDecimal(lector.GetDouble(2));
                        if (Math.Abs(montoTotal - totalCompra) > 0.01m
                            || Math.Abs(saldoCompra - montoTotal) > 0.01m)
                            saldoCompraInvalido = true;
                    }
                }
                if (saldoCompraInvalido)
                {
                    transaccion.Rollback();
                    return (false, "No se puede cancelar el ticket porque su deuda ya tuvo abonos o no coincide con el total original.");
                }

                using (var cmdProveedor = conexion.CreateCommand())
                {
                    cmdProveedor.Transaction = transaccion;
                    cmdProveedor.CommandText = @"
                        UPDATE Proveedores
                        SET SaldoPendiente = SaldoPendiente - @monto
                        WHERE Id = @id AND SaldoPendiente >= @monto;";
                    cmdProveedor.Parameters.AddWithValue("@monto", Convert.ToDouble(saldoCompra > 0m ? saldoCompra : totalCompra));
                    cmdProveedor.Parameters.AddWithValue("@id", proveedorId);
                    if (cmdProveedor.ExecuteNonQuery() != 1)
                    {
                        transaccion.Rollback();
                        return (false, "No se puede cancelar la compra: el saldo pendiente del proveedor no cubre el importe del ticket.");
                    }
                }

                if (compraId.HasValue)
                {
                    using var cmdCancelarCompra = conexion.CreateCommand();
                    cmdCancelarCompra.Transaction = transaccion;
                    cmdCancelarCompra.CommandText = "UPDATE ComprasProveedor SET SaldoRestante = 0 WHERE Id = @id;";
                    cmdCancelarCompra.Parameters.AddWithValue("@id", compraId.Value);
                    if (cmdCancelarCompra.ExecuteNonQuery() != 1)
                    {
                        transaccion.Rollback();
                        return (false, "No se pudo actualizar el saldo del ticket de compra.");
                    }
                }

                transaccion.Commit();
                return (true, "Stock y saldo de proveedor revertidos correctamente.");
            }
            catch (Exception ex)
            {
                transaccion.Rollback();
                return (false, $"Error al revertir las partidas de compra: {ex.Message}");
            }
        }
    }
}