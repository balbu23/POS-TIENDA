using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using MiPOS.Modelos;

namespace MiPOS.Datos
{
    public class RepositorioProductos
    {
        public (bool Exitoso, string Mensaje, int ProductoId) CrearProducto(Producto producto)
        {
            if (string.IsNullOrWhiteSpace(producto.CodigoBarras))
                return (false, "El código de barras o clave es obligatorio.", 0);

            if (string.IsNullOrWhiteSpace(producto.Nombre))
                return (false, "El nombre del producto es obligatorio.", 0);

            if (producto.PrecioVenta < 0 || producto.CostoPromedio < 0)
                return (false, "Los precios y costos no pueden ser negativos.", 0);

            string unidad = producto.EsGranel
                ? (string.IsNullOrWhiteSpace(producto.UnidadMedida) ? "KG" : producto.UnidadMedida.Trim().ToUpper())
                : "PZA";

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO Productos
                        (CodigoBarras, Nombre, EsGranel, UnidadMedida, PrecioVenta, CostoPromedio,
                         StockActual, StockMinimo, ControlaCaducidad, Activo, FechaCreacion)
                    VALUES
                        (@codigo, @nombre, @esGranel, @unidad, @precio, @costo,
                         @stock, @minimo, @caducidad, 1, @fecha);
                    SELECT last_insert_rowid();
                ";
                cmd.Parameters.AddWithValue("@codigo", producto.CodigoBarras.Trim());
                cmd.Parameters.AddWithValue("@nombre", producto.Nombre.Trim());
                cmd.Parameters.AddWithValue("@esGranel", producto.EsGranel ? 1 : 0);
                cmd.Parameters.AddWithValue("@unidad", unidad);
                cmd.Parameters.AddWithValue("@precio", Convert.ToDouble(producto.PrecioVenta));
                cmd.Parameters.AddWithValue("@costo", Convert.ToDouble(producto.CostoPromedio));
                cmd.Parameters.AddWithValue("@stock", Convert.ToDouble(producto.StockActual));
                cmd.Parameters.AddWithValue("@minimo", Convert.ToDouble(producto.StockMinimo));
                cmd.Parameters.AddWithValue("@caducidad", producto.ControlaCaducidad ? 1 : 0);
                cmd.Parameters.AddWithValue("@fecha", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                long id = (long)cmd.ExecuteScalar()!;
                return (true, "Producto guardado correctamente.", (int)id);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return (false, "Ya existe un producto registrado con ese código de barras.", 0);
            }
        }

        public Producto? ObtenerPorCodigo(string codigoBarras)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, CodigoBarras, Nombre, EsGranel, UnidadMedida, PrecioVenta, CostoPromedio,
                       StockActual, StockMinimo, ControlaCaducidad, Activo, FechaCreacion
                FROM Productos
                WHERE LOWER(CodigoBarras) = LOWER(@codigo) AND Activo = 1
                LIMIT 1;
            ";
            cmd.Parameters.AddWithValue("@codigo", codigoBarras.Trim());

            using var lector = cmd.ExecuteReader();
            return lector.Read() ? MapearProducto(lector) : null;
        }

        public List<Producto> Buscar(string filtro = "")
        {
            var lista = new List<Producto>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();

            if (string.IsNullOrWhiteSpace(filtro))
            {
                cmd.CommandText = @"
                    SELECT Id, CodigoBarras, Nombre, EsGranel, UnidadMedida, PrecioVenta, CostoPromedio,
                           StockActual, StockMinimo, ControlaCaducidad, Activo, FechaCreacion
                    FROM Productos
                    WHERE Activo = 1
                    ORDER BY Nombre ASC;";
            }
            else
            {
                cmd.CommandText = @"
                    SELECT Id, CodigoBarras, Nombre, EsGranel, UnidadMedida, PrecioVenta, CostoPromedio,
                           StockActual, StockMinimo, ControlaCaducidad, Activo, FechaCreacion
                    FROM Productos
                    WHERE Activo = 1
                      AND (LOWER(Nombre) LIKE LOWER(@filtro) OR LOWER(CodigoBarras) LIKE LOWER(@filtro))
                    ORDER BY Nombre ASC;";
                cmd.Parameters.AddWithValue("@filtro", $"%{filtro.Trim()}%");
            }

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
                lista.Add(MapearProducto(lector));

            return lista;
        }

        private static Producto MapearProducto(SqliteDataReader lector)
        {
            return new Producto
            {
                Id = lector.GetInt32(0),
                CodigoBarras = lector.GetString(1),
                Nombre = lector.GetString(2),
                EsGranel = lector.GetInt32(3) == 1,
                UnidadMedida = lector.GetString(4),
                PrecioVenta = Convert.ToDecimal(lector.GetDouble(5)),
                CostoPromedio = Convert.ToDecimal(lector.GetDouble(6)),
                StockActual = Convert.ToDecimal(lector.GetDouble(7)),
                StockMinimo = Convert.ToDecimal(lector.GetDouble(8)),
                ControlaCaducidad = lector.GetInt32(9) == 1,
                Activo = lector.GetInt32(10) == 1,
                FechaCreacion = lector.GetString(11)
            };
        }

        public (bool Exitoso, string Mensaje) ActualizarProducto(Producto producto)
        {
            if (producto.Id <= 0)
                return (false, "Selecciona un producto válido para actualizar." );

            if (string.IsNullOrWhiteSpace(producto.CodigoBarras))
                return (false, "El código de barras o clave es obligatorio.");

            if (string.IsNullOrWhiteSpace(producto.Nombre))
                return (false, "El nombre del producto es obligatorio.");

            if (producto.PrecioVenta < 0 || producto.CostoPromedio < 0 || producto.StockMinimo < 0)
                return (false, "Los precios, costos y stock mínimo no pueden ser negativos.");

            string unidad = producto.EsGranel
                ? (string.IsNullOrWhiteSpace(producto.UnidadMedida) ? "KG" : producto.UnidadMedida.Trim().ToUpper())
                : "PZA";

            try
            {
                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = @"
                    UPDATE Productos
                    SET CodigoBarras = @codigo,
                        Nombre = @nombre,
                        EsGranel = @esGranel,
                        UnidadMedida = @unidad,
                        PrecioVenta = @precio,
                        CostoPromedio = @costo,
                        StockMinimo = @minimo,
                        ControlaCaducidad = @caducidad
                    WHERE Id = @id;";
                cmd.Parameters.AddWithValue("@codigo", producto.CodigoBarras.Trim());
                cmd.Parameters.AddWithValue("@nombre", producto.Nombre.Trim());
                cmd.Parameters.AddWithValue("@esGranel", producto.EsGranel ? 1 : 0);
                cmd.Parameters.AddWithValue("@unidad", unidad);
                cmd.Parameters.AddWithValue("@precio", Convert.ToDouble(producto.PrecioVenta));
                cmd.Parameters.AddWithValue("@costo", Convert.ToDouble(producto.CostoPromedio));
                cmd.Parameters.AddWithValue("@minimo", Convert.ToDouble(producto.StockMinimo));
                cmd.Parameters.AddWithValue("@caducidad", producto.ControlaCaducidad ? 1 : 0);
                cmd.Parameters.AddWithValue("@id", producto.Id);

                int afectados = cmd.ExecuteNonQuery();
                return afectados > 0
                    ? (true, "Producto actualizado correctamente.")
                    : (false, "No se encontró el producto a actualizar.");
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return (false, "Ya existe otro producto con ese código de barras.");
            }
        }
public List<Producto> ObtenerTodosIncluyendoBajas(string filtro = "")
        {
            var lista = new List<Producto>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();

            if (string.IsNullOrWhiteSpace(filtro))
            {
                cmd.CommandText = @"
                    SELECT Id, CodigoBarras, Nombre, EsGranel, UnidadMedida, PrecioVenta, CostoPromedio,
                           StockActual, StockMinimo, ControlaCaducidad, Activo, FechaCreacion
                    FROM Productos
                    ORDER BY Activo DESC, Nombre ASC;";
            }
            else
            {
                cmd.CommandText = @"
                    SELECT Id, CodigoBarras, Nombre, EsGranel, UnidadMedida, PrecioVenta, CostoPromedio,
                           StockActual, StockMinimo, ControlaCaducidad, Activo, FechaCreacion
                    FROM Productos
                    WHERE LOWER(Nombre) LIKE LOWER(@filtro) OR LOWER(CodigoBarras) LIKE LOWER(@filtro)
                    ORDER BY Activo DESC, Nombre ASC;";
                cmd.Parameters.AddWithValue("@filtro", $"%{filtro.Trim()}%");
            }

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
                lista.Add(MapearProducto(lector));

            return lista;
        }

        public (bool Exitoso, string Mensaje) CambiarEstadoActivo(int productoId, bool activo)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "UPDATE Productos SET Activo = @activo WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@activo", activo ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", productoId);

            int filas = cmd.ExecuteNonQuery();
            return filas > 0
                ? (true, activo ? "Producto reactivado (Alta)." : "Producto dado de baja.")
                : (false, "No se encontró el producto.");
        }

    }
}