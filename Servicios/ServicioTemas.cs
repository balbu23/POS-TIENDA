using System.Windows;
using System.Windows.Media;
using MiPOS.Datos;

namespace MiPOS.Servicios
{
    public static class ServicioTemas
    {
        private readonly static RepositorioUsuarios _repositorioUsuarios = new();

        public static void AplicarTema(bool temaOscuro, bool guardarEnUsuario = false)
        {
            var recursos = Application.Current.Resources;

            if (temaOscuro)
            {
                recursos["ColorFondoPrincipal"] = new SolidColorBrush(Color.FromRgb(15, 23, 42));    // #0F172A
                recursos["ColorSuperficie"] = new SolidColorBrush(Color.FromRgb(30, 41, 59));        // #1E293B
                recursos["ColorTextoPrincipal"] = new SolidColorBrush(Color.FromRgb(248, 250, 252)); // #F8FAFC
                recursos["ColorTextoSecundario"] = new SolidColorBrush(Color.FromRgb(148, 163, 184));// #94A3B8
            }
            else
            {
                recursos["ColorFondoPrincipal"] = new SolidColorBrush(Color.FromRgb(244, 246, 249)); // #F4F6F9
                recursos["ColorSuperficie"] = new SolidColorBrush(Color.FromRgb(255, 255, 255));     // #FFFFFF
                recursos["ColorTextoPrincipal"] = new SolidColorBrush(Color.FromRgb(30, 41, 59));    // #1E293B
                recursos["ColorTextoSecundario"] = new SolidColorBrush(Color.FromRgb(100, 116, 139));// #64748B
            }

            if (guardarEnUsuario && SesionActual.UsuarioActivo != null)
            {
                SesionActual.UsuarioActivo.TemaOscuro = temaOscuro;
                _repositorioUsuarios.ActualizarTemaUsuario(SesionActual.UsuarioActivo.Id, temaOscuro);
            }
        }
    }
}