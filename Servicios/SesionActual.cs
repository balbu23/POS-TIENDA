using System;
using MiPOS.Modelos;

namespace MiPOS.Servicios
{
    public static class SesionActual
    {
        public static Usuario? UsuarioActivo { get; private set; }
        public static DateTime UltimaActividad { get; private set; } = DateTime.Now;

        public static bool EstaAutenticado => UsuarioActivo != null;

        public static void IniciarSesion(Usuario usuario)
        {
            UsuarioActivo = usuario;
            UltimaActividad = DateTime.Now;
        }

        public static void CerrarSesion()
        {
            UsuarioActivo = null;
        }

        public static void RegistrarActividad()
        {
            UltimaActividad = DateTime.Now;
        }

        public static bool EsSupervisorOAdmin()
        {
            return UsuarioActivo != null &&
                   (UsuarioActivo.Rol == "Supervisor" || UsuarioActivo.Rol == "Administrador");
        }

        public static bool EsAdministrador()
        {
            return UsuarioActivo != null && UsuarioActivo.Rol == "Administrador";
        }
    }
}