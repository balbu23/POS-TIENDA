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
                recursos["ColorFondoPrincipal"] = new SolidColorBrush(Color.FromRgb(7, 24, 33));
                recursos["ColorSuperficie"] = new SolidColorBrush(Color.FromRgb(20, 90, 76));
                recursos["ColorTextoPrincipal"] = new SolidColorBrush(Color.FromRgb(241, 238, 231));
                recursos["ColorTextoSecundario"] = new SolidColorBrush(Color.FromRgb(169, 229, 209));
            }
            else
            {
                recursos["ColorFondoPrincipal"] = new SolidColorBrush(Color.FromRgb(241, 238, 231));
                recursos["ColorSuperficie"] = new SolidColorBrush(Color.FromRgb(255, 255, 255));
                recursos["ColorTextoPrincipal"] = new SolidColorBrush(Color.FromRgb(7, 24, 33));
                recursos["ColorTextoSecundario"] = new SolidColorBrush(Color.FromRgb(20, 90, 76));
            }

            if (guardarEnUsuario && SesionActual.UsuarioActivo != null)
            {
                SesionActual.UsuarioActivo.TemaOscuro = temaOscuro;
                _repositorioUsuarios.ActualizarTemaUsuario(SesionActual.UsuarioActivo.Id, temaOscuro);
            }
        }
    }
}