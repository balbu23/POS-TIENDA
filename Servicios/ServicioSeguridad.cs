using System;
using System.Security.Cryptography;

namespace MiPOS.Servicios
{
    public static class ServicioSeguridad
    {
        private const int TamanoSalt = 16;
        private const int TamanoHash = 32;
        private const int Iteraciones = 100_000;

        /// <summary>
        /// Genera un hash seguro con salt aleatorio. Formato: iteraciones.saltBase64.hashBase64
        /// </summary>
        public static string HashearSecreto(string textoPlano)
        {
            if (string.IsNullOrWhiteSpace(textoPlano))
                throw new ArgumentException("El valor a proteger no puede estar vacío.");

            byte[] salt = RandomNumberGenerator.GetBytes(TamanoSalt);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
                textoPlano,
                salt,
                Iteraciones,
                HashAlgorithmName.SHA256,
                TamanoHash);

            return $"{Iteraciones}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
        }

        /// <summary>
        /// Verifica una contraseña o PIN contra su hash guardado usando comparación en tiempo constante.
        /// </summary>
        public static bool VerificarSecreto(string textoPlano, string? hashGuardado)
        {
            if (string.IsNullOrWhiteSpace(textoPlano) || string.IsNullOrWhiteSpace(hashGuardado))
                return false;

            string[] partes = hashGuardado.Split('.');
            if (partes.Length != 3)
                return false;

            if (!int.TryParse(partes[0], out int iteraciones) || iteraciones <= 0)
                return false;

            byte[] salt = Convert.FromBase64String(partes[1]);
            byte[] hashEsperado = Convert.FromBase64String(partes[2]);

            byte[] hashCalculado = Rfc2898DeriveBytes.Pbkdf2(
                textoPlano,
                salt,
                iteraciones,
                HashAlgorithmName.SHA256,
                hashEsperado.Length);

            return CryptographicOperations.FixedTimeEquals(hashCalculado, hashEsperado);
        }
    }
}