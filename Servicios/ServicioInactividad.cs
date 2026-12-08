using System;
using System.Windows.Threading;

namespace MiPOS.Servicios
{
    public class ServicioInactividad
    {
        private readonly DispatcherTimer _temporizador;
        private readonly TimeSpan _tiempoLimite;
        private readonly Action _alExpirar;

        public ServicioInactividad(TimeSpan tiempoLimite, Action alExpirar)
        {
            _tiempoLimite = tiempoLimite;
            _alExpirar = alExpirar;

            _temporizador = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(15)
            };
            _temporizador.Tick += Temporizador_Tick;
        }

        public void Iniciar()
        {
            SesionActual.RegistrarActividad();
            _temporizador.Start();
        }

        public void Detener()
        {
            _temporizador.Stop();
        }

        private void Temporizador_Tick(object? sender, EventArgs e)
        {
            if (!SesionActual.EstaAutenticado)
                return;

            if (DateTime.Now - SesionActual.UltimaActividad >= _tiempoLimite)
            {
                _temporizador.Stop();
                _alExpirar();
            }
        }
    }
}