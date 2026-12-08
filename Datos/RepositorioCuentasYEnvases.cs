using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Datos
{
    public class RepositorioCuentasYEnvases
    {
        // --- PROVEEDORES ---

        public List<Proveedor> ObtenerProveedores(bool incluirInactivos = false)
        {
            var lista = new List<Proveedor>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, Empresa, Nombre, Telefono, SaldoPendiente, Activo
                FROM Proveedores
                WHERE @incluirInactivos = 1 OR Activo = 1
                ORDER BY Activo DESC, Empresa;";
            cmd.Parameters.AddWithValue("@incluirInactivos", incluirInactivos ? 1 : 0);

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new Proveedor
                {
                    Id = lector.GetInt32(0),
                    Empresa = lector.GetString(1),
                    Nombre = lector.GetString(2),
                    Telefono = lector.IsDBNull(3) ? null : lector.GetString(3),
                    SaldoPendiente = Convert.ToDecimal(lector.GetDouble(4)),
                    Activo = lector.GetInt32(5) == 1
                });
            }
            return lista;
        }

        public (bool Exitoso, string Mensaje) CambiarEstadoProveedor(int proveedorId, bool activo)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "UPDATE Proveedores SET Activo = @activo WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@activo", activo ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", proveedorId);
            return cmd.ExecuteNonQuery() == 1
                ? (true, "Estado del proveedor actualizado.")
                : (false, "No se encontró el proveedor.");
        }

     public (bool Exitoso, string Mensaje) CrearProveedor(string empresa, string nombre, string? telefono, decimal saldoInicial = 0)
        {
            if (string.IsNullOrWhiteSpace(nombre))
                return (false, "El nombre del proveedor es obligatorio.");

            if (saldoInicial < 0)
                return (false, "El saldo inicial no puede ser negativo.");

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO Proveedores (Empresa, Nombre, Telefono, SaldoPendiente, Activo)
                    VALUES (@empresa, @nombre, @tel, @saldo, 1);";
                cmd.Parameters.AddWithValue("@empresa", empresa.Trim());
                cmd.Parameters.AddWithValue("@nombre", nombre.Trim());
                cmd.Parameters.AddWithValue("@tel", string.IsNullOrWhiteSpace(telefono) ? DBNull.Value : telefono.Trim());
                cmd.Parameters.AddWithValue("@saldo", Convert.ToDouble(saldoInicial));
                cmd.ExecuteNonQuery();

                return (true, "Proveedor registrado correctamente.");
            }
            catch (Exception ex)
            {
                return (false, $"Error al guardar proveedor: {ex.Message}");
            }
        }

        public (bool Exitoso, string Mensaje) ActualizarProveedor(Proveedor proveedor)
        {
            if (proveedor.Id <= 0 || string.IsNullOrWhiteSpace(proveedor.Empresa))
                return (false, "Selecciona un proveedor válido e indica la empresa.");

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    UPDATE Proveedores
                    SET Empresa = @empresa, Nombre = @nombre, Telefono = @telefono
                    WHERE Id = @id;";
                cmd.Parameters.AddWithValue("@empresa", proveedor.Empresa.Trim());
                cmd.Parameters.AddWithValue("@nombre", (proveedor.Nombre ?? string.Empty).Trim());
                cmd.Parameters.AddWithValue("@telefono", string.IsNullOrWhiteSpace(proveedor.Telefono)
                    ? DBNull.Value
                    : proveedor.Telefono.Trim());
                cmd.Parameters.AddWithValue("@id", proveedor.Id);

                return cmd.ExecuteNonQuery() == 1
                    ? (true, "Proveedor actualizado correctamente.")
                    : (false, "No se encontró el proveedor.");
            }
            catch (SqliteException ex)
            {
                return (false, $"Error al actualizar proveedor: {ex.Message}");
            }
        }

        public (bool Exitoso, string Mensaje) AumentarSaldoPendienteProveedor(int proveedorId, decimal monto)
        {
            if (proveedorId <= 0 || monto <= 0m)
                return (false, "El proveedor y el importe de la compra deben ser válidos.");

            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                UPDATE Proveedores
                SET SaldoPendiente = SaldoPendiente + @monto
                WHERE Id = @id AND Activo = 1;";
            cmd.Parameters.AddWithValue("@monto", Convert.ToDouble(monto));
            cmd.Parameters.AddWithValue("@id", proveedorId);

            return cmd.ExecuteNonQuery() == 1
                ? (true, "Saldo del proveedor actualizado.")
                : (false, "El proveedor no existe o está inactivo.");
        }

        public (bool Exitoso, string Mensaje) EstablecerSaldoPendienteProveedor(int proveedorId, decimal saldo)
        {
            if (proveedorId <= 0 || saldo < 0m)
                return (false, "El proveedor y el saldo deben ser válidos.");

            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "UPDATE Proveedores SET SaldoPendiente = @saldo WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@saldo", Convert.ToDouble(saldo));
            cmd.Parameters.AddWithValue("@id", proveedorId);
            return cmd.ExecuteNonQuery() == 1
                ? (true, "Saldo del proveedor sincronizado.")
                : (false, "No se encontró el proveedor.");
        }

        public (bool Exitoso, string Mensaje, string? Folio) RegistrarAbonoProveedor(
            int proveedorId,
            decimal monto,
            string metodoPago,
            int usuarioId)
        {
            if (monto <= 0)
                return (false, "El monto del abono debe ser mayor a cero.", null);

            using var conexion = ConexionBD.ObtenerConexion();
            using var tx = conexion.BeginTransaction();

            try
            {
                using var cmdSaldo = conexion.CreateCommand();
                cmdSaldo.Transaction = tx;
                cmdSaldo.CommandText = "SELECT SaldoPendiente FROM Proveedores WHERE Id = @id;";
                cmdSaldo.Parameters.AddWithValue("@id", proveedorId);
                var objSaldo = cmdSaldo.ExecuteScalar();

                if (objSaldo == null)
                {
                    tx.Rollback();
                    return (false, "Proveedor no encontrado.", null);
                }

                decimal saldoActual = Convert.ToDecimal(objSaldo);
                if (monto > saldoActual)
                {
                    tx.Rollback();
                    return (false, $"El abono ({monto:C2}) supera el saldo pendiente ({saldoActual:C2}).", null);
                }

                string folio = ServicioFolios.GenerarSiguienteFolio("PAG", conexion, tx);
                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                using var cmdAbono = conexion.CreateCommand();
                cmdAbono.Transaction = tx;
                cmdAbono.CommandText = @"
                    INSERT INTO AbonosProveedor (Folio, ProveedorId, Monto, MetodoPago, UsuarioId, FechaHora)
                    VALUES (@folio, @provId, @monto, @metodo, @userId, @fecha);";
                cmdAbono.Parameters.AddWithValue("@folio", folio);
                cmdAbono.Parameters.AddWithValue("@provId", proveedorId);
                cmdAbono.Parameters.AddWithValue("@monto", Convert.ToDouble(monto));
                cmdAbono.Parameters.AddWithValue("@metodo", metodoPago);
                cmdAbono.Parameters.AddWithValue("@userId", usuarioId);
                cmdAbono.Parameters.AddWithValue("@fecha", ahora);
                cmdAbono.ExecuteNonQuery();

                using var cmdAct = conexion.CreateCommand();
                cmdAct.Transaction = tx;
                cmdAct.CommandText = "UPDATE Proveedores SET SaldoPendiente = SaldoPendiente - @monto WHERE Id = @id;";
                cmdAct.Parameters.AddWithValue("@monto", Convert.ToDouble(monto));
                cmdAct.Parameters.AddWithValue("@id", proveedorId);
                cmdAct.ExecuteNonQuery();

                tx.Commit();
                return (true, $"Abono registrado con folio {folio}.", folio);
            }
            catch (Exception ex)
            {
                tx.Rollback();
                return (false, $"Error al registrar abono a proveedor: {ex.Message}", null);
            }
        }

        // --- CLIENTES (CUENTA CORRIENTE / FIADO) ---

        public List<Cliente> ObtenerClientes(bool incluirInactivos = false)
        {
            var lista = new List<Cliente>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, Nombre, Telefono, LimiteCredito, SaldoActual, Activo
                FROM Clientes
                WHERE @incluirInactivos = 1 OR Activo = 1
                ORDER BY Activo DESC, Nombre;";
            cmd.Parameters.AddWithValue("@incluirInactivos", incluirInactivos ? 1 : 0);

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new Cliente
                {
                    Id = lector.GetInt32(0),
                    Nombre = lector.GetString(1),
                    Telefono = lector.IsDBNull(2) ? null : lector.GetString(2),
                    LimiteCredito = Convert.ToDecimal(lector.GetDouble(3)),
                    SaldoActual = Convert.ToDecimal(lector.GetDouble(4)),
                    Activo = lector.GetInt32(5) == 1
                });
            }
            return lista;
        }

        public (bool Exitoso, string Mensaje) CambiarEstadoCliente(int clienteId, bool activo)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "UPDATE Clientes SET Activo = @activo WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@activo", activo ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", clienteId);
            return cmd.ExecuteNonQuery() == 1
                ? (true, "Estado del cliente actualizado.")
                : (false, "No se encontró el cliente.");
        }

      public (bool Exitoso, string Mensaje) CrearCliente(string nombre, string? telefono, decimal limiteCredito)
        {
            if (string.IsNullOrWhiteSpace(nombre))
                return (false, "El nombre del cliente es obligatorio.");

            if (limiteCredito < 0)
                return (false, "El límite de crédito no puede ser negativo.");

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO Clientes (Nombre, Telefono, LimiteCredito, SaldoActual, Activo)
                    VALUES (@nombre, @tel, @limite, 0, 1);";
                cmd.Parameters.AddWithValue("@nombre", nombre.Trim());
                cmd.Parameters.AddWithValue("@tel", string.IsNullOrWhiteSpace(telefono) ? DBNull.Value : telefono.Trim());
                cmd.Parameters.AddWithValue("@limite", Convert.ToDouble(limiteCredito));
                cmd.ExecuteNonQuery();

                return (true, "Cliente registrado correctamente.");
            }
            catch (Exception ex)
            {
                return (false, $"Error al guardar cliente: {ex.Message}");
            }
        }

        public (bool Exitoso, string Mensaje) ActualizarCliente(Cliente cliente)
        {
            if (cliente.Id <= 0 || string.IsNullOrWhiteSpace(cliente.Nombre))
                return (false, "Selecciona un cliente válido e indica su nombre.");
            if (cliente.LimiteCredito < 0m)
                return (false, "El límite de crédito no puede ser negativo.");

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    UPDATE Clientes
                    SET Nombre = @nombre, Telefono = @telefono, LimiteCredito = @limite
                    WHERE Id = @id;";
                cmd.Parameters.AddWithValue("@nombre", cliente.Nombre.Trim());
                cmd.Parameters.AddWithValue("@telefono", string.IsNullOrWhiteSpace(cliente.Telefono)
                    ? DBNull.Value
                    : cliente.Telefono.Trim());
                cmd.Parameters.AddWithValue("@limite", Convert.ToDouble(cliente.LimiteCredito));
                cmd.Parameters.AddWithValue("@id", cliente.Id);

                return cmd.ExecuteNonQuery() == 1
                    ? (true, "Cliente actualizado correctamente.")
                    : (false, "No se encontró el cliente.");
            }
            catch (SqliteException ex)
            {
                return (false, $"Error al actualizar cliente: {ex.Message}");
            }
        }

        public (bool Exitoso, string Mensaje) RegistrarMovimientoCliente(
            int clienteId,
            string tipoMovimiento, // "Cargo" o "Abono"
            decimal monto,
            string? referencia,
            int usuarioId)
        {
            if (monto <= 0)
                return (false, "El monto debe ser mayor a cero.");

            if (tipoMovimiento != "Cargo" && tipoMovimiento != "Abono")
                return (false, "Tipo de movimiento inválido.");

            using var conexion = ConexionBD.ObtenerConexion();
            using var tx = conexion.BeginTransaction();

            try
            {
                using var cmdCli = conexion.CreateCommand();
                cmdCli.Transaction = tx;
                cmdCli.CommandText = @"
                    SELECT LimiteCredito, SaldoActual
                    FROM Clientes
                    WHERE Id = @id AND (@tipo = 'Abono' OR Activo = 1);";
                cmdCli.Parameters.AddWithValue("@id", clienteId);
                cmdCli.Parameters.AddWithValue("@tipo", tipoMovimiento);

                using var lector = cmdCli.ExecuteReader();
                if (!lector.Read())
                {
                    tx.Rollback();
                    return (false, "Cliente no encontrado.");
                }

                decimal limite = Convert.ToDecimal(lector.GetDouble(0));
                decimal saldoActual = Convert.ToDecimal(lector.GetDouble(1));
                lector.Close();

                decimal nuevoSaldo = saldoActual;

                if (tipoMovimiento == "Cargo")
                {
                    if (saldoActual + monto > limite)
                    {
                        tx.Rollback();
                        return (false, $"Se excede el límite de crédito. Disponible: {(limite - saldoActual):C2}.");
                    }
                    nuevoSaldo = saldoActual + monto;
                }
                else
                {
                    if (monto > saldoActual)
                    {
                        tx.Rollback();
                        return (false, $"El abono ({monto:C2}) supera el saldo actual ({saldoActual:C2}).");
                    }
                    nuevoSaldo = saldoActual - monto;
                }

                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                using var cmdMov = conexion.CreateCommand();
                cmdMov.Transaction = tx;
                cmdMov.CommandText = @"
                    INSERT INTO MovimientosCliente (ClienteId, TipoMovimiento, Monto, Referencia, UsuarioId, FechaHora)
                    VALUES (@cliId, @tipo, @monto, @ref, @userId, @fecha);";
                cmdMov.Parameters.AddWithValue("@cliId", clienteId);
                cmdMov.Parameters.AddWithValue("@tipo", tipoMovimiento);
                cmdMov.Parameters.AddWithValue("@monto", Convert.ToDouble(monto));
                cmdMov.Parameters.AddWithValue("@ref", string.IsNullOrWhiteSpace(referencia) ? DBNull.Value : referencia.Trim());
                cmdMov.Parameters.AddWithValue("@userId", usuarioId);
                cmdMov.Parameters.AddWithValue("@fecha", ahora);
                cmdMov.ExecuteNonQuery();

                using var cmdUpd = conexion.CreateCommand();
                cmdUpd.Transaction = tx;
                cmdUpd.CommandText = "UPDATE Clientes SET SaldoActual = @saldo WHERE Id = @id;";
                cmdUpd.Parameters.AddWithValue("@saldo", Convert.ToDouble(nuevoSaldo));
                cmdUpd.Parameters.AddWithValue("@id", clienteId);
                cmdUpd.ExecuteNonQuery();

                tx.Commit();
                return (true, $"{tipoMovimiento} registrado. Nuevo saldo: {nuevoSaldo:C2}.");
            }
            catch (Exception ex)
            {
                tx.Rollback();
                return (false, $"Error al registrar movimiento de cliente: {ex.Message}");
            }
        }

        // --- ENVASES RETORNABLES ---

        public List<EnvaseRetornable> ObtenerEnvases()
        {
            var lista = new List<EnvaseRetornable>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT e.Id, e.ProductoId, p.Nombre, e.DescripcionEnvase, e.PrecioEnvase, e.StockEnvasesVacios
                FROM EnvasesRetornables e
                INNER JOIN Productos p ON p.Id = e.ProductoId
                ORDER BY p.Nombre;";

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new EnvaseRetornable
                {
                    Id = lector.GetInt32(0),
                    ProductoId = lector.GetInt32(1),
                    NombreProducto = lector.GetString(2),
                    DescripcionEnvase = lector.GetString(3),
                    PrecioEnvase = Convert.ToDecimal(lector.GetDouble(4)),
                    StockEnvasesVacios = Convert.ToDecimal(lector.GetDouble(5))
                });
            }
            return lista;
        }

       public (bool Exitoso, string Mensaje) ConfigurarEnvase(int productoId, string descripcion, decimal precioEnvase, decimal stockInicial = 0)
        {
            if (string.IsNullOrWhiteSpace(descripcion))
                return (false, "Indica la descripción del envase.");

            if (precioEnvase < 0 || stockInicial < 0)
                return (false, "Los valores no pueden ser negativos.");

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO EnvasesRetornables (ProductoId, DescripcionEnvase, PrecioEnvase, StockEnvasesVacios)
                    VALUES (@prodId, @desc, @precio, @stock)
                    ON CONFLICT(ProductoId) DO UPDATE SET
                        DescripcionEnvase = excluded.DescripcionEnvase,
                        PrecioEnvase = excluded.PrecioEnvase,
                        StockEnvasesVacios = excluded.StockEnvasesVacios;";
                cmd.Parameters.AddWithValue("@prodId", productoId);
                cmd.Parameters.AddWithValue("@desc", descripcion.Trim());
                cmd.Parameters.AddWithValue("@precio", Convert.ToDouble(precioEnvase));
                cmd.Parameters.AddWithValue("@stock", Convert.ToDouble(stockInicial));
                cmd.ExecuteNonQuery();

                return (true, "Configuración de envase guardada.");
            }
            catch (Exception ex)
            {
                return (false, $"Error al guardar envase: {ex.Message}");
            }
        }

        /// <summary>
        /// Registra devolución física (suma envases vacíos al inventario) o cobro por pérdida (calcula monto a cobrar).
        /// </summary>
        public (bool Exitoso, string Mensaje, decimal MontoCobrado) RegistrarMovimientoEnvase(
            int productoId,
            string tipoMovimiento, // "DevueltoFisico" o "CobradoPerdida"
            decimal cantidad,
            int usuarioId,
            int? clienteId = null)
        {
            if (cantidad <= 0)
                return (false, "La cantidad debe ser mayor a cero.", 0);

            if (tipoMovimiento != "DevueltoFisico" && tipoMovimiento != "CobradoPerdida")
                return (false, "Tipo de movimiento de envase no válido.", 0);

            using var conexion = ConexionBD.ObtenerConexion();
            using var tx = conexion.BeginTransaction();

            try
            {
                using var cmdEnv = conexion.CreateCommand();
                cmdEnv.Transaction = tx;
                cmdEnv.CommandText = "SELECT PrecioEnvase, StockEnvasesVacios FROM EnvasesRetornables WHERE ProductoId = @prodId;";
                cmdEnv.Parameters.AddWithValue("@prodId", productoId);

                using var lector = cmdEnv.ExecuteReader();
                if (!lector.Read())
                {
                    tx.Rollback();
                    return (false, "El producto no tiene envase retornable configurado.", 0);
                }

                decimal precioEnvase = Convert.ToDecimal(lector.GetDouble(0));
                lector.Close();

                decimal montoCobrado = tipoMovimiento == "CobradoPerdida" ? cantidad * precioEnvase : 0;
                string ahora = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                if (tipoMovimiento == "DevueltoFisico")
                {
                    using var cmdSumar = conexion.CreateCommand();
                    cmdSumar.Transaction = tx;
                    cmdSumar.CommandText = @"
                        UPDATE EnvasesRetornables
                        SET StockEnvasesVacios = StockEnvasesVacios + @cant
                        WHERE ProductoId = @prodId;";
                    cmdSumar.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                    cmdSumar.Parameters.AddWithValue("@prodId", productoId);
                    cmdSumar.ExecuteNonQuery();
                }

                using var cmdMov = conexion.CreateCommand();
                cmdMov.Transaction = tx;
                cmdMov.CommandText = @"
                    INSERT INTO MovimientosEnvase
                        (ProductoId, ClienteId, TipoMovimiento, Cantidad, MontoCobrado, UsuarioId, FechaHora)
                    VALUES
                        (@prodId, @cliId, @tipo, @cant, @monto, @userId, @fecha);";
                cmdMov.Parameters.AddWithValue("@prodId", productoId);
                cmdMov.Parameters.AddWithValue("@cliId", clienteId.HasValue ? clienteId.Value : DBNull.Value);
                cmdMov.Parameters.AddWithValue("@tipo", tipoMovimiento);
                cmdMov.Parameters.AddWithValue("@cant", Convert.ToDouble(cantidad));
                cmdMov.Parameters.AddWithValue("@monto", Convert.ToDouble(montoCobrado));
                cmdMov.Parameters.AddWithValue("@userId", usuarioId);
                cmdMov.Parameters.AddWithValue("@fecha", ahora);
                cmdMov.ExecuteNonQuery();

                tx.Commit();

                string msg = tipoMovimiento == "DevueltoFisico"
                    ? $"Devolución física registrada (+{cantidad} envases vacíos)."
                    : $"Cobro por envase no devuelto: {montoCobrado:C2}.";

                return (true, msg, montoCobrado);
            }
            catch (Exception ex)
            {
                tx.Rollback();
                return (false, $"Error en movimiento de envase: {ex.Message}", 0);
            }
        }
    }
}