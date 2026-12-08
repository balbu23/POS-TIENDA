using System;
using Microsoft.Data.Sqlite;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Datos
{
    public class RepositorioUsuarios
    {
        /// <summary>
        /// Si no existe ningún usuario en la base de datos, crea el administrador inicial.
        /// Usuario inicial: admin | Contraseña inicial: 1234 | PIN supervisor: 0000
        /// </summary>
        public void AsegurarUsuarioInicial()
        {
            using var conexion = ConexionBD.ObtenerConexion();

            using var cmdContar = conexion.CreateCommand();
            cmdContar.CommandText = "SELECT COUNT(*) FROM Usuarios;";
            long totalUsuarios = (long)cmdContar.ExecuteScalar()!;

            if (totalUsuarios > 0)
                return;

            using var cmdInsertar = conexion.CreateCommand();
            cmdInsertar.CommandText = @"
                INSERT INTO Usuarios
                    (Nombre, Usuario, PasswordHash, PinHash, Rol, TemaOscuro, IntentosFallidos, Bloqueado, Activo, FechaCreacion)
                VALUES
                    (@nombre, @usuario, @passwordHash, @pinHash, 'Administrador', 0, 0, 0, 1, @fecha);
            ";
            cmdInsertar.Parameters.AddWithValue("@nombre", "Administrador Principal");
            cmdInsertar.Parameters.AddWithValue("@usuario", "admin");
            cmdInsertar.Parameters.AddWithValue("@passwordHash", ServicioSeguridad.HashearSecreto("1234"));
            cmdInsertar.Parameters.AddWithValue("@pinHash", ServicioSeguridad.HashearSecreto("0000"));
            cmdInsertar.Parameters.AddWithValue("@fecha", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmdInsertar.ExecuteNonQuery();
        }

        public Usuario? ObtenerPorUsuario(string nombreUsuario)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, Nombre, Usuario, PasswordHash, PinHash, Rol, TemaOscuro,
                       IntentosFallidos, Bloqueado, Activo, FechaCreacion
                FROM Usuarios
                WHERE LOWER(Usuario) = LOWER(@usuario)
                LIMIT 1;
            ";
            cmd.Parameters.AddWithValue("@usuario", nombreUsuario.Trim());

            using var lector = cmd.ExecuteReader();
            if (!lector.Read())
                return null;

            return new Usuario
            {
                Id = lector.GetInt32(0),
                Nombre = lector.GetString(1),
                NombreUsuario = lector.GetString(2),
                PasswordHash = lector.GetString(3),
                PinHash = lector.IsDBNull(4) ? null : lector.GetString(4),
                Rol = lector.GetString(5),
                TemaOscuro = lector.GetInt32(6) == 1,
                IntentosFallidos = lector.GetInt32(7),
                Bloqueado = lector.GetInt32(8) == 1,
                Activo = lector.GetInt32(9) == 1,
                FechaCreacion = lector.GetString(10)
            };
        }

        public (bool Exitoso, string Mensaje, Usuario? Usuario) ValidarLogin(string nombreUsuario, string password)
        {
            var usuario = ObtenerPorUsuario(nombreUsuario);

            if (usuario == null)
                return (false, "Usuario o contraseña incorrectos.", null);

            if (!usuario.Activo)
                return (false, "Este usuario se encuentra inactivo.", null);

            if (usuario.Bloqueado)
                return (false, "Usuario bloqueado por intentos fallidos. Solicite apoyo a un administrador.", null);

            if (!ServicioSeguridad.VerificarSecreto(password, usuario.PasswordHash))
            {
                int nuevosIntentos = usuario.IntentosFallidos + 1;
                bool bloquearAhora = nuevosIntentos >= 5;

                RegistrarIntentoFallido(usuario.Id, nuevosIntentos, bloquearAhora);

                return bloquearAhora
                    ? (false, "Se alcanzó el límite de 5 intentos fallidos. El usuario ha quedado bloqueado.", null)
                    : (false, $"Credenciales incorrectas. Intento {nuevosIntentos} de 5.", null);
            }

            ReiniciarIntentosFallidos(usuario.Id);
            usuario.IntentosFallidos = 0;
            usuario.Bloqueado = false;

            return (true, "Inicio de sesión correcto.", usuario);
        }

        private void RegistrarIntentoFallido(int usuarioId, int intentos, bool bloquear)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                UPDATE Usuarios
                SET IntentosFallidos = @intentos,
                    Bloqueado = @bloqueado
                WHERE Id = @id;
            ";
            cmd.Parameters.AddWithValue("@intentos", intentos);
            cmd.Parameters.AddWithValue("@bloqueado", bloquear ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", usuarioId);
            cmd.ExecuteNonQuery();
        }

        private void ReiniciarIntentosFallidos(int usuarioId)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                UPDATE Usuarios
                SET IntentosFallidos = 0
                WHERE Id = @id;
            ";
            cmd.Parameters.AddWithValue("@id", usuarioId);
            cmd.ExecuteNonQuery();
        }

        public void ActualizarTemaUsuario(int usuarioId, bool temaOscuro)
        {
            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "UPDATE Usuarios SET TemaOscuro = @tema WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@tema", temaOscuro ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", usuarioId);
            cmd.ExecuteNonQuery();
        }

        public (bool Autorizado, string Mensaje, Usuario? Autorizador) ValidarPinSupervisor(string pin)
        {
            if (string.IsNullOrWhiteSpace(pin))
                return (false, "Ingresa el PIN de supervisor.", null);

            using var conexion = ConexionBD.ObtenerConexion();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = @"
                SELECT Id, Nombre, Usuario, PasswordHash, PinHash, Rol, TemaOscuro,
                       IntentosFallidos, Bloqueado, Activo, FechaCreacion
                FROM Usuarios
                WHERE Activo = 1
                  AND Bloqueado = 0
                  AND Rol IN ('Supervisor', 'Administrador')
                  AND PinHash IS NOT NULL;
            ";

            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                var candidato = new Usuario
                {
                    Id = lector.GetInt32(0),
                    Nombre = lector.GetString(1),
                    NombreUsuario = lector.GetString(2),
                    PasswordHash = lector.GetString(3),
                    PinHash = lector.IsDBNull(4) ? null : lector.GetString(4),
                    Rol = lector.GetString(5),
                    TemaOscuro = lector.GetInt32(6) == 1,
                    IntentosFallidos = lector.GetInt32(7),
                    Bloqueado = lector.GetInt32(8) == 1,
                    Activo = lector.GetInt32(9) == 1,
                    FechaCreacion = lector.GetString(10)
                };

                if (ServicioSeguridad.VerificarSecreto(pin.Trim(), candidato.PinHash))
                    return (true, "Autorización concedida.", candidato);
            }

            return (false, "PIN incorrecto o sin permisos de supervisor.", null);
        }
    }
}