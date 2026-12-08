using System;

namespace MiPOS.Modelos
{
    public class Usuario
    {
        public int Id { get; set; }
        public string Nombre { get; set; } = string.Empty;
        public string NombreUsuario { get; set; } = string.Empty;
        public string PasswordHash { get; set; } = string.Empty;
        public string? PinHash { get; set; }
        public string Rol { get; set; } = "Cajero"; // Cajero, Supervisor, Administrador
        public bool TemaOscuro { get; set; }
        public int IntentosFallidos { get; set; }
        public bool Bloqueado { get; set; }
        public bool Activo { get; set; } = true;
        public string FechaCreacion { get; set; } = string.Empty;
    }
}