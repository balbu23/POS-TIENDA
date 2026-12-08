using System;
using Microsoft.Data.Sqlite;

namespace MiPOS.Servicios
{
    public static class ServicioFolios
    {
        public static string GenerarSiguienteFolio(string tipo, SqliteConnection conexion, SqliteTransaction transaccion)
        {
            using var cmdActualizar = conexion.CreateCommand();
            cmdActualizar.Transaction = transaccion;
            cmdActualizar.CommandText = "UPDATE Folios SET UltimoNumero = UltimoNumero + 1 WHERE Tipo = @tipo;";
            cmdActualizar.Parameters.AddWithValue("@tipo", tipo);
            int filas = cmdActualizar.ExecuteNonQuery();

            if (filas == 0)
                throw new InvalidOperationException($"Tipo de folio no válido: {tipo}");

            using var cmdLeer = conexion.CreateCommand();
            cmdLeer.Transaction = transaccion;
            cmdLeer.CommandText = "SELECT UltimoNumero FROM Folios WHERE Tipo = @tipo;";
            cmdLeer.Parameters.AddWithValue("@tipo", tipo);
            long numero = (long)cmdLeer.ExecuteScalar()!;

            string fecha = DateTime.Now.ToString("yyyyMMdd");
            return $"{tipo}-{fecha}-{numero:D5}";
        }
    }
}