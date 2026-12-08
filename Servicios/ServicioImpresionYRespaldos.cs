using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.IO;
using System.Text;
using MiPOS.Datos;
using MiPOS.Modelos;

namespace MiPOS.Servicios
{
    public class ServicioImpresionYRespaldos
    {
        public string ConstruirTextoTicket(
            string folio,
            string cajero,
            List<ItemVenta> items,
            decimal total,
            decimal cambio,
            bool esCopia)
        {
            var sb = new StringBuilder();
            sb.AppendLine("========================================");
            sb.AppendLine("                MiPOS                   ");
            if (esCopia)
                sb.AppendLine("              *** COPIA ***             ");
            sb.AppendLine("========================================");
            sb.AppendLine($"Folio : {folio}");
            sb.AppendLine($"Fecha : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Cajero: {cajero}");
            sb.AppendLine("----------------------------------------");

            foreach (var item in items)
            {
                sb.AppendLine($"{item.Nombre}");
                sb.AppendLine($"  {item.Cantidad} {item.UnidadMedida} x {item.PrecioUnitario:C2} = {item.Subtotal:C2}");
            }

            sb.AppendLine("----------------------------------------");
            sb.AppendLine($"TOTAL : {total:C2}");
            sb.AppendLine($"CAMBIO: {cambio:C2}");
            sb.AppendLine("========================================");
            sb.AppendLine("       ¡Gracias por su preferencia!       ");

            return sb.ToString();
        }

        public (bool ImpresoEnActo, string Mensaje) EnviarTicket(
            string folio,
            string cajero,
            List<ItemVenta> items,
            decimal total,
            decimal cambio,
            bool forzarCopia = false)
        {
            bool esCopia = forzarCopia;
            string contenido = ConstruirTextoTicket(folio, cajero, items, total, cambio, esCopia);

            bool hayImpresora = PrinterSettings.InstalledPrinters.Count > 0;
            if (!hayImpresora)
            {
                esCopia = true;
                contenido = ConstruirTextoTicket(folio, cajero, items, total, cambio, esCopia);
                EncolarTicket(folio, esCopia, contenido, "Pendiente");
                return (false, "No se detectó impresora; ticket guardado en cola como COPIA.");
            }

            try
            {
                var doc = new PrintDocument();
                doc.PrintPage += (_, args) =>
                {
                    using var fuente = new System.Drawing.Font("Consolas", 9);
                    args.Graphics?.DrawString(contenido, fuente, System.Drawing.Brushes.Black, 10, 10);
                };
                doc.Print();

                EncolarTicket(folio, esCopia, contenido, "Impreso");
                return (true, esCopia ? "Copia de ticket enviada a impresión." : "Ticket enviado a impresión.");
            }
            catch (Exception ex)
            {
                esCopia = true;
                contenido = ConstruirTextoTicket(folio, cajero, items, total, cambio, esCopia);
                EncolarTicket(folio, esCopia, contenido, "Error");
                return (false, $"Error al imprimir ({ex.Message}); guardado en cola como COPIA.");
            }
        }

        private void EncolarTicket(string folio, bool esCopia, string contenido, string estado)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO ColaImpresion (FolioReferencia, EsCopia, ContenidoTicket, Estado, FechaCreacion)
                VALUES (@folio, @copia, @contenido, @estado, @fecha);";
            cmd.Parameters.AddWithValue("@folio", folio);
            cmd.Parameters.AddWithValue("@copia", esCopia ? 1 : 0);
            cmd.Parameters.AddWithValue("@contenido", contenido);
            cmd.Parameters.AddWithValue("@estado", estado);
            cmd.Parameters.AddWithValue("@fecha", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.ExecuteNonQuery();
        }

        public (bool Exitoso, string Mensaje, string? RutaRespaldo) CrearRespaldoBaseDatos()
        {
            try
            {
                if (!File.Exists(ConexionBD.RutaBD))
                    return (false, "No se encontró pos.db para respaldar.", null);

                string carpetaRespaldos = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MiPOS",
                    "Respaldos");

                if (!Directory.Exists(carpetaRespaldos))
                    Directory.CreateDirectory(carpetaRespaldos);

                string nombreArchivo = $"pos_respaldo_{DateTime.Now:yyyyMMdd_HHmmss}.db";
                string destino = Path.Combine(carpetaRespaldos, nombreArchivo);

                File.Copy(ConexionBD.RutaBD, destino, overwrite: true);

                using var conexion = ConexionBD.ObtenerConexion();
                using var cmd = conexion.CreateCommand();
                cmd.CommandText = "INSERT INTO Respaldos (RutaArchivo, FechaHora) VALUES (@ruta, @fecha);";
                cmd.Parameters.AddWithValue("@ruta", destino);
                cmd.Parameters.AddWithValue("@fecha", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.ExecuteNonQuery();

                return (true, $"Respaldo creado en:\n{destino}", destino);
            }
            catch (Exception ex)
            {
                return (false, $"Error al crear respaldo: {ex.Message}", null);
            }
        }
    }
}