using System.Windows;
using MiPOS.Datos;
using MiPOS.Vistas;

namespace MiPOS
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            ConexionBD.InicializarBaseDeDatos();

            var login = new VentanaLogin();
            bool? autenticado = login.ShowDialog();

            if (autenticado == true)
            {
                var ventanaPrincipal = new MainWindow();
                MainWindow = ventanaPrincipal;
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                ventanaPrincipal.Show();
            }
            else
            {
                Shutdown();
            }
        }
    }
}