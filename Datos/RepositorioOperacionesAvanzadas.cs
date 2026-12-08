using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace MiPOS.Datos
{
    public class LoteCaducidadInfo
    {
        public string Producto { get; set; } = string.Empty;
        public string CodigoLote { get; set; } = string.Empty;
        public string FechaCaducidad { get; set; } = string.Empty;
        public decimal CantidadDisponible { get; set; }
    }
    public class MermaInfo
    {
        public string Folio { get; set; } = string.Empty;
        public string Producto { get; set; } = string.Empty;
        public decimal Cantidad { get; set; }
        public decimal MontoPerdida { get; set; }
        public string Motivo { get; set; } = string.Empty;
        public bool RequiereReposicion { get; set; }
        public string FechaHora { get; set; } = string.Empty;
    }

    public class CompraProveedorInfo
    {
        public string FolioCompra { get; set; } = string.Empty;
        public string Proveedor { get; set; } = string.Empty;
        public decimal MontoTotal { get; set; }
        public decimal SaldoRestante { get; set; }
        public string FechaHora { get; set; } = string.Empty;
    }
    public class AbonoProveedorInfo
    {
        public string Folio { get; set; } = string.Empty;
        public string Proveedor { get; set; } = string.Empty;
        public decimal Monto { get; set; }
        public string MetodoPago { get; set; } = string.Empty;
        public string FechaHora { get; set; } = string.Empty;
    }

    public class PromocionInfo
    {
        public int Id { get; set; }
        public string Nombre { get; set; } = string.Empty;
        public string Tipo { get; set; } = string.Empty;
        public decimal Valor { get; set; }
        public bool Activa { get; set; }
    }

    public class VentaResumenInfo
    {
        public int Id { get; set; }
        public string Folio { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public decimal Cambio { get; set; }
        public string Estado { get; set; } = string.Empty;
        public string FechaHora { get; set; } = string.Empty;
    }

    public class RepositorioOperacionesAvanzadas
    {
        public List<LoteCaducidadInfo> ObtenerLotesProximosACaducar(int dias = 7)
        {
            var lista = new List<LoteCaducidadInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT p.Nombre, l.CodigoLote, l.FechaCaducidad, l.CantidadDisponible
                FROM LotesProducto l
                INNER JOIN Productos p ON p.Id = l.ProductoId
                WHERE l.CantidadDisponible > 0
                  AND date(l.FechaCaducidad) <= date('now', '+' || @dias || ' days', 'localtime')
                ORDER BY date(l.FechaCaducidad) ASC;";
            cmd.Parameters.AddWithValue("@dias", dias);

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new LoteCaducidadInfo
                {
                    Producto = lector.GetString(0),
                    CodigoLote = lector.GetString(1),
                    FechaCaducidad = lector.GetString(2),
                    CantidadDisponible = Convert.ToDecimal(lector.GetDouble(3))
                });
            }
            return lista;
        }

        public List<PromocionInfo> ObtenerPromociones()
        {
            var lista = new List<PromocionInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "SELECT Id, Nombre, Tipo, Valor, Activa FROM Promociones ORDER BY Id DESC;";

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new PromocionInfo
                {
                    Id = lector.GetInt32(0),
                    Nombre = lector.GetString(1),
                    Tipo = lector.GetString(2),
                    Valor = Convert.ToDecimal(lector.GetDouble(3)),
                    Activa = lector.GetInt32(4) == 1
                });
            }
            return lista;
        }

        public (bool Exitoso, string Mensaje) CrearPromocion(string nombre, string tipo, decimal valor)
        {
            if (string.IsNullOrWhiteSpace(nombre))
                return (false, "El nombre de la promoción es obligatorio.");

            if (valor < 0)
                return (false, "El valor no puede ser negativo.");

            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO Promociones (Nombre, Tipo, Valor, Activa)
                VALUES (@nombre, @tipo, @valor, 1);";
            cmd.Parameters.AddWithValue("@nombre", nombre.Trim());
            cmd.Parameters.AddWithValue("@tipo", tipo);
            cmd.Parameters.AddWithValue("@valor", Convert.ToDouble(valor));
            cmd.ExecuteNonQuery();

            return (true, "Promoción guardada.");
        }

        public List<VentaResumenInfo> ObtenerHistorialVentas(int limite = 100)
        {
            var lista = new List<VentaResumenInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, Folio, Total, Cambio, Estado, FechaHora
                FROM Ventas
                ORDER BY Id DESC
                LIMIT @limite;";
            cmd.Parameters.AddWithValue("@limite", limite);

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new VentaResumenInfo
                {
                    Id = lector.GetInt32(0),
                    Folio = lector.GetString(1),
                    Total = Convert.ToDecimal(lector.GetDouble(2)),
                    Cambio = Convert.ToDecimal(lector.GetDouble(3)),
                    Estado = lector.GetString(4),
                    FechaHora = lector.GetString(5)
                });
            }
            return lista;
        }

        public List<MermaInfo> ObtenerHistorialMermas(int limite = 100)
        {
            var lista = new List<MermaInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT m.Folio, p.Nombre, m.Cantidad, m.MontoPerdida, m.Motivo,
                       m.RequiereReposicionProveedor, m.FechaHora
                FROM Mermas m
                INNER JOIN Productos p ON p.Id = m.ProductoId
                ORDER BY m.Id DESC
                LIMIT @limite;";
            cmd.Parameters.AddWithValue("@limite", limite);

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new MermaInfo
                {
                    Folio = lector.GetString(0),
                    Producto = lector.GetString(1),
                    Cantidad = Convert.ToDecimal(lector.GetDouble(2)),
                    MontoPerdida = Convert.ToDecimal(lector.GetDouble(3)),
                    Motivo = lector.GetString(4),
                    RequiereReposicion = lector.GetInt32(5) == 1,
                    FechaHora = lector.GetString(6)
                });
            }
            return lista;
        }

        public List<CompraProveedorInfo> ObtenerComprasProveedores()
        {
            var lista = new List<CompraProveedorInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT c.FolioCompra, pr.Nombre, c.MontoTotal, c.SaldoRestante, c.FechaHora
                FROM ComprasProveedor c
                INNER JOIN Proveedores pr ON pr.Id = c.ProveedorId
                ORDER BY c.Id DESC;";

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new CompraProveedorInfo
                {
                    FolioCompra = lector.GetString(0),
                    Proveedor = lector.GetString(1),
                    MontoTotal = Convert.ToDecimal(lector.GetDouble(2)),
                    SaldoRestante = Convert.ToDecimal(lector.GetDouble(3)),
                    FechaHora = lector.GetString(4)
                });
            }
            return lista;
        }

        public List<AbonoProveedorInfo> ObtenerPagosProveedores()
        {
            var lista = new List<AbonoProveedorInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT a.Folio, pr.Nombre, a.Monto, a.MetodoPago, a.FechaHora
                FROM AbonosProveedor a
                INNER JOIN Proveedores pr ON pr.Id = a.ProveedorId
                ORDER BY a.Id DESC;";

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new AbonoProveedorInfo
                {
                    Folio = lector.GetString(0),
                    Proveedor = lector.GetString(1),
                    Monto = Convert.ToDecimal(lector.GetDouble(2)),
                    MetodoPago = lector.GetString(3),
                    FechaHora = lector.GetString(4)
                });
            }
            return lista;
        }

        public List<VentaResumenInfo> ObtenerVentasDelDia()
        {
            var lista = new List<VentaResumenInfo>();
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, Folio, Total, Cambio, Estado, FechaHora
                FROM Ventas
                WHERE date(FechaHora) = date('now', 'localtime')
                ORDER BY Id DESC;";

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                lista.Add(new VentaResumenInfo
                {
                    Id = lector.GetInt32(0),
                    Folio = lector.GetString(1),
                    Total = Convert.ToDecimal(lector.GetDouble(2)),
                    Cambio = Convert.ToDecimal(lector.GetDouble(3)),
                    Estado = lector.GetString(4),
                    FechaHora = lector.GetString(5)
                });
            }
            return lista;
        }
    }
}