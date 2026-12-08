using System.Windows;
using MiPOS.Datos;
using MiPOS.Modelos;

namespace MiPOS.Vistas
{
    public partial class VentanaPinSupervisor : Window
    {
        private readonly RepositorioUsuarios _repositorioUsuarios = new();
        public Usuario? SupervisorAutorizador { get; private set; }

        public VentanaPinSupervisor(string? descripcionAccion = null)
        {
            InitializeComponent();

            if (!string.IsNullOrWhiteSpace(descripcionAccion))
                TxtMotivoAccion.Text = descripcionAccion;

            TxtPin.Focus();
        }

        private void BtnAutorizar_Click(object sender, RoutedEventArgs e)
        {
            TxtError.Text = string.Empty;

            var resultado = _repositorioUsuarios.ValidarPinSupervisor(TxtPin.Password);
            if (!resultado.Autorizado || resultado.Autorizador == null)
            {
                TxtError.Text = resultado.Mensaje;
                TxtPin.Clear();
                TxtPin.Focus();
                return;
            }

            SupervisorAutorizador = resultado.Autorizador;
            DialogResult = true;
            Close();
        }

        private void BtnCancelar_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}