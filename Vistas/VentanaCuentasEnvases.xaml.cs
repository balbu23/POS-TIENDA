using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaCuentasEnvases : Window
    {
        private readonly RepositorioCuentasYEnvases _repo = new();
        private readonly RepositorioUsuarios _repoUsuarios = new();
        private readonly RepositorioVentas _repoVentas = new();

        private List<ItemProveedorUI> _proveedores = new();
        private List<ItemClienteUI> _clientes = new();
        private List<ItemDeudaEnvaseUI> _deudasEnvases = new();

        private string _filtroVisitaSeleccionado = "TODOS";
        private string _filtroCategoriaCliente = "TODOS";

        private ItemProveedorUI? _proveedorEnEdicion;
        private ItemClienteUI? _clienteEnEdicion;
        private ItemDeudaEnvaseUI? _envaseEnEdicion;

        private readonly DatosBitacoraCuentas _bitacora;
        private int _capasOpacasActivas;

        private const int DiasUmbralLapsoPerdido = 15;
        private static readonly string RutaBitacora = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "bitacora_cuentas_envases.json");
        private static readonly JsonSerializerOptions OpcionesJson = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        public static event Action? DeudasEnvasesActualizadas;

        public VentanaCuentasEnvases()
        {
            InitializeComponent();
            _bitacora = CargarBitacora();

            Loaded += (_, _) => RefrescarTodo();
            CatalogoEnvasesService.EnvasesActualizados += OnEnvasesActualizados;
            DeudasEnvasesActualizadas += OnEnvasesActualizados;
            SincronizacionPosService.VentasTurnoActualizadas += OnVentasTurnoActualizadas;
            SuscribirEventoSincronizacion("ProveedoresActualizados", OnProveedoresActualizados);

            Closed += (_, _) =>
            {
                CatalogoEnvasesService.EnvasesActualizados -= OnEnvasesActualizados;
                DeudasEnvasesActualizadas -= OnEnvasesActualizados;
                SincronizacionPosService.VentasTurnoActualizadas -= OnVentasTurnoActualizadas;
            };

            MostrarPestana(1);
        }

        private void OnEnvasesActualizados() => Dispatcher.Invoke(CargarDeudasEnvases);
        private void OnProveedoresActualizados() => Dispatcher.Invoke(CargarProveedores);
        private void OnVentasTurnoActualizadas() => Dispatcher.Invoke(CargarClientes);

        #region API Estática POS

        public static void RegistrarDeudaEnvaseCliente(
            int clienteId, string clienteNombre, int? catalogoEnvaseId, int productoIdBd,
            string envaseNombre, string descripcion, decimal precioDeposito, decimal cantidadDebida, string? folioTicket = null)
        {
            if (cantidadDebida <= 0m) return;

            var bitacora = CargarBitacora();
            string folio = string.IsNullOrWhiteSpace(folioTicket) ? $"ENV-{DateTime.Now:yyyyMMdd-HHmmss}" : folioTicket.Trim();

            var reg = new DeudaEnvaseClienteRegistro
            {
                Id = bitacora.SiguienteIdDeudaEnvase++,
                ClienteId = clienteId,
                ClienteNombre = string.IsNullOrWhiteSpace(clienteNombre) ? "Cliente General" : clienteNombre.Trim(),
                CatalogoEnvaseId = catalogoEnvaseId,
                ProductoIdBd = productoIdBd,
                EnvaseNombre = string.IsNullOrWhiteSpace(envaseNombre) ? "Envase retornable" : envaseNombre.Trim(),
                Descripcion = string.IsNullOrWhiteSpace(descripcion) ? "Retornable pendiente de entrega" : descripcion.Trim(),
                PrecioDeposito = Math.Max(0m, precioDeposito),
                CantidadDebida = cantidadDebida,
                FolioTicket = folio,
                Fecha = DateTime.Now
            };

            reg.Movimientos.Add(new MovimientoEnvaseRegistro
            {
                Id = bitacora.SiguienteIdMovimientoEnvase++,
                Fecha = DateTime.Now,
                TipoMovimiento = "Cargo inicial en venta",
                PiezasAfectadas = cantidadDebida,
                MontoAfectado = Math.Round(cantidadDebida * reg.PrecioDeposito, 2),
                Nota = $"Registrado desde ticket {folio}"
            });

            bitacora.DeudasEnvasesClientes.Add(reg);
            GuardarBitacoraEstatica(bitacora);
            DeudasEnvasesActualizadas?.Invoke();
        }

        public static void RegistrarCompraProveedor(int proveedorId, string folioTicket, string concepto, decimal totalNota, int diasPlazo = 0, bool pagada = false)
        {
            if (proveedorId <= 0 || totalNota <= 0m) return;

            var bitacora = CargarBitacora();
            DateTime ahora = DateTime.Now;
            bitacora.ComprasProveedores.Add(new CompraProveedorTicket
            {
                Id = bitacora.SiguienteIdCompraProv++,
                ProveedorId = proveedorId,
                FolioTicket = string.IsNullOrWhiteSpace(folioTicket) ? $"COMP-{ahora:yyyyMMdd-HHmmss}" : folioTicket.Trim(),
                Fecha = ahora,
                Concepto = string.IsNullOrWhiteSpace(concepto) ? "Recepción de mercancía" : concepto.Trim(),
                Total = totalNota,
                Abonado = pagada ? totalNota : 0m,
                DiasPlazo = Math.Max(0, diasPlazo),
                FechaVencimiento = diasPlazo > 0 ? ahora.AddDays(diasPlazo) : null,
                FechaLiquidacion = pagada ? ahora : null
            });

            GuardarBitacoraEstatica(bitacora);
            NotificarSincronizacionProveedores();
        }

        #endregion

        #region Navegación, Overlay Opaco y Seguridad de Administrador

        private void BtnTabProveedores_Click(object sender, RoutedEventArgs e) => MostrarPestana(1);
        private void BtnTabClientes_Click(object sender, RoutedEventArgs e) => MostrarPestana(2);
        private void BtnTabEnvases_Click(object sender, RoutedEventArgs e) => MostrarPestana(3);
        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        private void MostrarPestana(int tab)
        {
            PanelPestanaProveedores.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelPestanaClientes.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
            PanelPestanaEnvases.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;

            var activo = (Style)FindResource("BotonTabActivo");
            var inactivo = (Style)FindResource("BotonTabInactivo");
            BtnTabProveedores.Style = tab == 1 ? activo : inactivo;
            BtnTabClientes.Style = tab == 2 ? activo : inactivo;
            BtnTabEnvases.Style = tab == 3 ? activo : inactivo;
        }

        private void RefrescarTodo()
        {
            CargarProveedores();
            CargarClientes();
            CargarDeudasEnvases();
        }

        private bool? MostrarDialogoConFondoOpaco(Window dlg)
        {
            dlg.Owner = this;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _capasOpacasActivas++;
            OverlayFondoOpaco.Visibility = Visibility.Visible;
            try
            {
                return dlg.ShowDialog();
            }
            finally
            {
                if (--_capasOpacasActivas <= 0)
                {
                    _capasOpacasActivas = 0;
                    OverlayFondoOpaco.Visibility = Visibility.Collapsed;
                }
            }
        }

        private bool SolicitarAutorizacionAdministrador(string titulo, string detalle)
        {
            var dlg = CrearVentanaBase("Autorización de Administrador", 420, 0, "#F1F5F1", false);
            var stack = new StackPanel();

            stack.Children.Add(CrearBadge("SEGURIDAD • CLAVE DE ADMINISTRADOR", "#DCEBF3", "#1D5B79", new Thickness(0, 0, 0, 10)));
            stack.Children.Add(CrearTexto(titulo, 17.5, FontWeights.ExtraBold, "#143628"));
            stack.Children.Add(CrearTexto(detalle, 12.5, FontWeights.Normal, "#4A665A", new Thickness(0, 4, 0, 14), true));

            stack.Children.Add(CrearTexto("Usuario Administrador *:", 12, FontWeights.Bold, "#143628", new Thickness(0, 0, 0, 5)));
            var txtUser = new TextBox { Style = (Style)FindResource("CampoTexto"), Text = "admin", Margin = new Thickness(0, 0, 0, 12) };
            stack.Children.Add(txtUser);

            stack.Children.Add(CrearTexto("Clave / PIN de Administrador *:", 12, FontWeights.Bold, "#143628", new Thickness(0, 0, 0, 5)));
            var borderPin = new Border { Height = 38, Background = BrushHex("#E5F1F8"), BorderBrush = BrushHex("#9CC2D6"), BorderThickness = new Thickness(1.3), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 10, 0) };
            var txtPin = new PasswordBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14, Foreground = BrushHex("#143628") };
            borderPin.Child = txtPin;
            stack.Children.Add(borderPin);

            var txtError = CrearTexto("", 12, FontWeights.Bold, "#A32B2B", new Thickness(0, 10, 0, 0), true);
            txtError.Visibility = Visibility.Collapsed;
            stack.Children.Add(txtError);

            bool autorizado = false;
            void Validar()
            {
                var res = _repoUsuarios.ValidarLogin(txtUser.Text.Trim(), txtPin.Password);
                if (!res.Exitoso || res.Usuario == null)
                {
                    txtError.Text = string.IsNullOrWhiteSpace(res.Mensaje) ? "Credenciales incorrectas." : res.Mensaje;
                    txtError.Visibility = Visibility.Visible;
                    txtPin.Clear();
                    txtPin.Focus();
                    return;
                }

                bool esAdmin = res.Usuario.NombreUsuario.Equals("admin", StringComparison.OrdinalIgnoreCase) ||
                               new[] { "Rol", "TipoUsuario", "Perfil", "Nivel" }.Any(p => (LeerProp<string>(res.Usuario, p) ?? "").Contains("Admin", StringComparison.OrdinalIgnoreCase)) ||
                               LeerProp<bool?>(res.Usuario, "EsAdministrador") == true;

                if (!esAdmin)
                {
                    txtError.Text = "El usuario ingresado no tiene rol de Administrador.";
                    txtError.Visibility = Visibility.Visible;
                    txtPin.Clear();
                    return;
                }

                autorizado = true;
                dlg.Close();
            }

            txtPin.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Validar(); } };
            var btnCancelar = new Button { Content = "Cancelar", Style = (Style)FindResource("BotonRojoCancelar"), Margin = new Thickness(0, 0, 10, 0) };
            var btnOk = new Button { Content = "Autorizar", Style = (Style)FindResource("BotonVerde") };
            btnCancelar.Click += (_, _) => dlg.Close();
            btnOk.Click += (_, _) => Validar();

            var botones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            botones.Children.Add(btnCancelar);
            botones.Children.Add(btnOk);
            stack.Children.Add(botones);

            dlg.Content = EnvolverEnCard(stack, "#1D5B79", 1.6);
            dlg.Loaded += (_, _) => txtPin.Focus();
            MostrarDialogoConFondoOpaco(dlg);
            return autorizado;
        }

        #endregion

        #region Módulo 1: Proveedores (Compras y Plazos)

        private void CargarProveedores()
        {
            var lista = _repo.ObtenerProveedores(true);
            bool cambio = false;

            foreach (var p in lista)
            {
                var tickets = _bitacora.ComprasProveedores.Where(t => t.ProveedorId == p.Id).ToList();
                if (tickets.Count == 0 && p.SaldoPendiente > 0m)
                {
                    int plazo = _bitacora.PlazoDiasPorProveedorId.GetValueOrDefault(p.Id, 0);
                    var t = new CompraProveedorTicket
                    {
                        Id = _bitacora.SiguienteIdCompraProv++,
                        ProveedorId = p.Id,
                        FolioTicket = $"COMP-{p.Id:D3}-01",
                        Fecha = DateTime.Now,
                        Concepto = "Saldo inicial registrado",
                        Total = p.SaldoPendiente,
                        DiasPlazo = plazo,
                        FechaVencimiento = plazo > 0 ? DateTime.Now.AddDays(plazo) : null
                    };
                    _bitacora.ComprasProveedores.Add(t);
                    tickets.Add(t);
                    cambio = true;
                }

                decimal saldoReal = tickets.Sum(t => t.SaldoPendiente);
                if (p.SaldoPendiente != saldoReal)
                {
                    ActualizarSaldoProveedorEnBd(p, saldoReal);
                }
            }

            if (cambio) GuardarBitacora();

            _proveedores = lista.Select(p =>
            {
                bool activo = p.Activo && !_bitacora.ProveedoresDadosDeBajaIds.Contains(p.Id);
                var tickets = _bitacora.ComprasProveedores.Where(t => t.ProveedorId == p.Id && t.SaldoPendiente > 0m).ToList();
                var dias = _bitacora.DiasVisitaPorProveedorId.GetValueOrDefault(p.Id) ?? new List<DayOfWeek>();
                int plazo = _bitacora.PlazoDiasPorProveedorId.GetValueOrDefault(p.Id, 0);
                string giro = _bitacora.GiroPorProveedorId.GetValueOrDefault(p.Id) ?? (plazo > 0 ? "Crédito / Distribución" : "Proveedor General");

                return new ItemProveedorUI(p, activo, tickets.Count, dias, plazo, giro);
            }).ToList();

            AplicarFiltroProveedores();
        }

        private void AplicarFiltroProveedores()
        {
            if (!IsLoaded) return;

            string q = TxtBuscarProveedor.Text.Trim().ToLowerInvariant();
            string estado = ObtenerTextoCombo(CboEstadoProv, "Activos");
            bool soloSaldo = ChkSoloProvConSaldo.IsChecked == true;

            var filtrados = _proveedores.Where(p =>
                (estado == "Todos (Alta / Baja)" || (estado == "Activos" ? p.Activo : !p.Activo)) &&
                CumpleFiltroVisita(p, _filtroVisitaSeleccionado) &&
                (!soloSaldo || p.TieneSaldoPendiente) &&
                (string.IsNullOrEmpty(q) || p.Empresa.ToLowerInvariant().Contains(q) || p.Nombre.ToLowerInvariant().Contains(q) ||
                 p.GiroTexto.ToLowerInvariant().Contains(q) || p.TelefonoTexto.ToLowerInvariant().Contains(q))
            )
            .OrderByDescending(p => p.VisitaHoy)
            .ThenByDescending(p => p.TieneSaldoPendiente)
            .ThenBy(p => p.Empresa)
            .ToList();

            ListaProveedoresControl.ItemsSource = filtrados;
            TxtSinProveedores.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtResumenProveedores.Text = $"{filtrados.Count} proveedores • Visitan hoy: {_proveedores.Count(p => p.Activo && p.VisitaHoy)} • Por pagar: {filtrados.Sum(p => p.SaldoPendiente):C2}";
        }

        private static bool CumpleFiltroVisita(ItemProveedorUI p, string f) => f switch
        {
            "LUN" => p.DiasVisita.Contains(DayOfWeek.Monday),
            "MAR" => p.DiasVisita.Contains(DayOfWeek.Tuesday),
            "MIE" => p.DiasVisita.Contains(DayOfWeek.Wednesday),
            "JUE" => p.DiasVisita.Contains(DayOfWeek.Thursday),
            "VIE" => p.DiasVisita.Contains(DayOfWeek.Friday),
            "SAB" => p.DiasVisita.Contains(DayOfWeek.Saturday),
            "DOM" => p.DiasVisita.Contains(DayOfWeek.Sunday),
            "CON_PLAZO" => p.PlazoDias > 0,
            _ => true
        };

        private void TxtBuscarProveedor_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltroProveedores();
        private void FiltroProveedores_Changed(object sender, RoutedEventArgs e) => AplicarFiltroProveedores();
        private void FiltroProveedores_SelectionChanged(object sender, SelectionChangedEventArgs e) => AplicarFiltroProveedores();
        private void ChipFiltroVisita_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string tag }) { _filtroVisitaSeleccionado = tag; AplicarFiltroProveedores(); }
        }

        private void BtnAbrirAltaProveedor_Click(object sender, RoutedEventArgs e)
        {
            if (!SolicitarAutorizacionAdministrador("Alta de Proveedor", "Ingresa la clave de Administrador para desbloquear el formulario de registro.")) return;
            LimpiarFormProveedor();
            PanelFormularioProveedor.Visibility = Visibility.Visible;
            TxtProvEmpresa.Focus();
        }

        private void BtnCancelarFormProveedor_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormProveedor();
            PanelFormularioProveedor.Visibility = Visibility.Collapsed;
        }

        private void LimpiarFormProveedor()
        {
            _proveedorEnEdicion = null;
            TxtTituloFormProv.Text = "Alta de Proveedor";
            BtnGuardarProveedor.Content = "Guardar Proveedor";
            TxtProvEmpresa.Clear();
            TxtProvNombre.Clear();
            TxtProvGiro.Clear();
            TxtProvTel.Clear();
            TxtProvPlazoDias.Text = "0";
            TglDiaLun.IsChecked = TglDiaMar.IsChecked = TglDiaMie.IsChecked = TglDiaJue.IsChecked = TglDiaVie.IsChecked = TglDiaSab.IsChecked = TglDiaDom.IsChecked = false;
        }

        private void BtnGuardarProveedor_Click(object sender, RoutedEventArgs e)
        {
            string empresa = TxtProvEmpresa.Text.Trim();
            if (string.IsNullOrWhiteSpace(empresa))
            {
                MessageBox.Show("El campo Empresa / Marca es obligatorio.", "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!int.TryParse(TxtProvPlazoDias.Text.Trim(), out int plazoDias) || plazoDias < 0 || plazoDias > 365)
            {
                MessageBox.Show("Ingresa un número válido de días de crédito en Plazos (0 a 365).", "Plazos", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var dias = new List<DayOfWeek>();
            if (TglDiaLun.IsChecked == true) dias.Add(DayOfWeek.Monday);
            if (TglDiaMar.IsChecked == true) dias.Add(DayOfWeek.Tuesday);
            if (TglDiaMie.IsChecked == true) dias.Add(DayOfWeek.Wednesday);
            if (TglDiaJue.IsChecked == true) dias.Add(DayOfWeek.Thursday);
            if (TglDiaVie.IsChecked == true) dias.Add(DayOfWeek.Friday);
            if (TglDiaSab.IsChecked == true) dias.Add(DayOfWeek.Saturday);
            if (TglDiaDom.IsChecked == true) dias.Add(DayOfWeek.Sunday);

            string contacto = TxtProvNombre.Text.Trim();
            string tel = TxtProvTel.Text.Trim();
            string giro = TxtProvGiro.Text.Trim();
            int provId;

            if (_proveedorEnEdicion == null)
            {
                var res = CrearProveedorCompatible(empresa, contacto, tel, 0m);
                if (!res.Exitoso) { MessageBox.Show(res.Mensaje, "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                provId = _repo.ObtenerProveedores(true).OrderByDescending(x => x.Id).First(x => x.Empresa.Equals(empresa, StringComparison.OrdinalIgnoreCase)).Id;
            }
            else
            {
                _proveedorEnEdicion.Entidad.Empresa = empresa;
                _proveedorEnEdicion.Entidad.Nombre = contacto;
                _proveedorEnEdicion.Entidad.Telefono = tel;
                var res = _repo.ActualizarProveedor(_proveedorEnEdicion.Entidad);
                if (!res.Exitoso) { MessageBox.Show(res.Mensaje, "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                provId = _proveedorEnEdicion.Id;
            }

            _bitacora.DiasVisitaPorProveedorId[provId] = dias;
            _bitacora.PlazoDiasPorProveedorId[provId] = plazoDias;
            if (!string.IsNullOrWhiteSpace(giro)) _bitacora.GiroPorProveedorId[provId] = giro;
            else _bitacora.GiroPorProveedorId.Remove(provId);

            GuardarBitacora();
            BtnCancelarFormProveedor_Click(sender, e);
            CargarProveedores();
            NotificarSincronizacionProveedores();
        }

        private void BtnEditarProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemProveedorUI prov }) return;
            if (!SolicitarAutorizacionAdministrador("Editar Proveedor", $"Autoriza modificar los datos de '{prov.Empresa}'.")) return;

            _proveedorEnEdicion = prov;
            TxtTituloFormProv.Text = $"Editar Proveedor: {prov.Empresa}";
            BtnGuardarProveedor.Content = "Guardar Cambios";
            TxtProvEmpresa.Text = prov.Empresa;
            TxtProvNombre.Text = prov.Nombre;
            TxtProvGiro.Text = _bitacora.GiroPorProveedorId.GetValueOrDefault(prov.Id, "");
            TxtProvTel.Text = prov.Telefono;
            TxtProvPlazoDias.Text = prov.PlazoDias.ToString();

            var set = new HashSet<DayOfWeek>(prov.DiasVisita);
            TglDiaLun.IsChecked = set.Contains(DayOfWeek.Monday);
            TglDiaMar.IsChecked = set.Contains(DayOfWeek.Tuesday);
            TglDiaMie.IsChecked = set.Contains(DayOfWeek.Wednesday);
            TglDiaJue.IsChecked = set.Contains(DayOfWeek.Thursday);
            TglDiaVie.IsChecked = set.Contains(DayOfWeek.Friday);
            TglDiaSab.IsChecked = set.Contains(DayOfWeek.Saturday);
            TglDiaDom.IsChecked = set.Contains(DayOfWeek.Sunday);

            PanelFormularioProveedor.Visibility = Visibility.Visible;
        }

        private void BtnToggleBajaProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemProveedorUI prov }) return;
            if (!SolicitarAutorizacionAdministrador(prov.Activo ? "Dar de Baja Proveedor" : "Reactivar Proveedor", $"Autoriza cambiar el estatus de '{prov.Empresa}'.")) return;

            bool nuevoEstado = !prov.Activo;
            var res = _repo.CambiarEstadoProveedor(prov.Id, nuevoEstado);
            if (!res.Exitoso) { MessageBox.Show(res.Mensaje, "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

            if (nuevoEstado) _bitacora.ProveedoresDadosDeBajaIds.Remove(prov.Id);
            else _bitacora.ProveedoresDadosDeBajaIds.Add(prov.Id);

            GuardarBitacora();
            CargarProveedores();
            NotificarSincronizacionProveedores();
        }

        private void BtnComprasProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ItemProveedorUI prov })
                AbrirModalTicketsProveedor(prov, soloPlazos: false);
        }

        private void BtnPlazosProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ItemProveedorUI prov })
                AbrirModalTicketsProveedor(prov, soloPlazos: true);
        }

        private void AbrirModalTicketsProveedor(ItemProveedorUI prov, bool soloPlazos)
        {
            string bgVentana = soloPlazos ? "#FAF3EA" : "#F1F5F1";
            string bordeCard = soloPlazos ? "#E6B87A" : "#CEDCD0";
            string bgSeccion = soloPlazos ? "#FDF3E7" : "#F7FAF7";
            string colorTitulo = soloPlazos ? "#9C4E00" : "#143628";

            var dlg = CrearVentanaBase(soloPlazos ? $"Plazos y Crédito — {prov.Empresa}" : $"Compras por Pagar — {prov.Empresa}", 1040, 660, bgVentana, true);
            var grid = CrearGridFilas(GridLength.Auto, new GridLength(12), GridLength.Auto, new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);

            var header = new DockPanel { LastChildFill = false };
            var izq = new StackPanel();
            izq.Children.Add(CrearTexto(soloPlazos ? $"Tickets a Plazos — {prov.Empresa}" : $"Compras por Pagar — {prov.Empresa}", 19, FontWeights.ExtraBold, colorTitulo));
            izq.Children.Add(CrearTexto(soloPlazos
                ? $"Ambientación de crédito • Plazo: {prov.PlazoCreditoTexto} • Contacto: {prov.ContactoTexto}"
                : $"Tickets activos pendientes de liquidación (sin historial permanente) • Contacto: {prov.ContactoTexto}", 12, FontWeights.Normal, "#5A776B", new Thickness(0, 3, 0, 0)));
            DockPanel.SetDock(izq, Dock.Left);
            header.Children.Add(izq);

            var badgeSaldoGlobal = CrearBadge($"Saldo Pendiente: {prov.SaldoPendiente:C2}", "#FAD9D9", "#A32B2B");
            badgeSaldoGlobal.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(badgeSaldoGlobal, Dock.Right);
            header.Children.Add(badgeSaldoGlobal);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            CompraProveedorTicket? ticketSel = null;
            var panelAbono = new Border
            {
                Visibility = Visibility.Collapsed,
                Background = BrushHex(soloPlazos ? "#FDF3E7" : "#F2F8FB"),
                BorderBrush = BrushHex(soloPlazos ? "#E07A22" : "#1D5B79"),
                BorderThickness = new Thickness(1.8),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(16, 12, 16, 14)
            };

            var stackAbono = new StackPanel();
            var topAbono = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
            var txtTicketInfo = CrearTexto("Ticket: ---", 13.5, FontWeights.ExtraBold, colorTitulo);
            var txtCajaInfo = CrearTexto($"Efectivo en caja: {ObtenerEfectivoCaja():C2}", 12.5, FontWeights.Bold, "#1D5B79");
            DockPanel.SetDock(txtTicketInfo, Dock.Left);
            DockPanel.SetDock(txtCajaInfo, Dock.Right);
            topAbono.Children.Add(txtTicketInfo);
            topAbono.Children.Add(txtCajaInfo);
            stackAbono.Children.Add(topAbono);

            var gForm = CrearGridColumnas(new GridLength(160), new GridLength(12), new GridLength(195), new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);

            var txtMonto = new TextBox { Style = (Style)FindResource("CampoTexto"), FontWeight = FontWeights.Bold };
            var cboMetodo = new ComboBox { Height = 38, SelectedIndex = 0 };
            cboMetodo.Items.Add(new ComboBoxItem { Content = "Efectivo de caja" });
            cboMetodo.Items.Add(new ComboBoxItem { Content = "Dinero externo" });
            cboMetodo.Items.Add(new ComboBoxItem { Content = "Transferencia" });
            var txtNota = new TextBox { Style = (Style)FindResource("CampoTexto") };
            var btnPagar = new Button { Content = "Confirmar Abono", Style = (Style)FindResource(soloPlazos ? "BotonAmbar" : "BotonVerde"), VerticalAlignment = VerticalAlignment.Bottom };

            AgregarCampoGrid(gForm, 0, "Monto ($) *:", txtMonto);
            AgregarCampoGrid(gForm, 2, "Método de pago *:", cboMetodo);
            AgregarCampoGrid(gForm, 4, "Referencia / Nota:", txtNota);
            Grid.SetColumn(btnPagar, 6);
            gForm.Children.Add(btnPagar);

            stackAbono.Children.Add(gForm);
            panelAbono.Child = stackAbono;
            Grid.SetRow(panelAbono, 2);
            grid.Children.Add(panelAbono);

            var contLista = new Border { Background = BrushHex(bgSeccion), BorderBrush = BrushHex(bordeCard), BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(11), Padding = new Thickness(12) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stackFilas = new StackPanel();
            scroll.Content = stackFilas;
            contLista.Child = scroll;
            Grid.SetRow(contLista, 4);
            grid.Children.Add(contLista);

            void Refrescar()
            {
                stackFilas.Children.Clear();
                var activos = _bitacora.ComprasProveedores
                    .Where(t => t.ProveedorId == prov.Id && t.SaldoPendiente > 0m)
                    .Where(t => !soloPlazos || t.EsAPlazos || prov.PlazoDias > 0)
                    .OrderBy(t => t.FechaVencimiento ?? t.Fecha)
                    .ToList();

                ((TextBlock)badgeSaldoGlobal.Child).Text = $"Saldo Pendiente: {activos.Sum(t => t.SaldoPendiente):C2}";

                if (activos.Count == 0)
                {
                    stackFilas.Children.Add(CrearTexto(soloPlazos ? "No hay tickets a plazos pendientes." : "No hay tickets pendientes por pagar.", 14, FontWeights.SemiBold, "#5A776B", new Thickness(0, 32, 0, 0), false, HorizontalAlignment.Center));
                    return;
                }

                foreach (var t in activos)
                {
                    int diasPlazo = t.DiasPlazo > 0 ? t.DiasPlazo : prov.PlazoDias;
                    DateTime? vence = t.FechaVencimiento ?? (diasPlazo > 0 ? t.Fecha.AddDays(diasPlazo) : null);
                    int diff = vence.HasValue ? (int)(vence.Value.Date - DateTime.Now.Date).TotalDays : 0;
                    string estadoPlazo = !vence.HasValue ? "Contado" : (diff < 0 ? $"Vencido hace {Math.Abs(diff)} d" : (diff == 0 ? "Vence hoy" : $"Vence en {diff} d"));

                    var fila = new Border { Background = Brushes.White, BorderBrush = BrushHex("#E5A3A3"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8) };
                    var rGrid = CrearGridColumnas(new GridLength(160), new GridLength(1.4, GridUnitType.Star), new GridLength(165), new GridLength(120), new GridLength(125), GridLength.Auto);

                    var spFolio = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    spFolio.Children.Add(CrearTexto(t.FolioTicket, 13.5, FontWeights.ExtraBold, soloPlazos ? "#9C4E00" : "#1D5B79"));
                    spFolio.Children.Add(CrearTexto(t.Fecha.ToString("dd/MM/yyyy"), 11.5, FontWeights.Normal, "#5A776B"));
                    Grid.SetColumn(spFolio, 0);

                    var tbConc = CrearTexto(t.Concepto, 13, FontWeights.SemiBold, "#143628", default, true);
                    tbConc.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(tbConc, 1);

                    var badgeVence = CrearBadge(estadoPlazo, diff < 0 ? "#FAD9D9" : (soloPlazos ? "#FDE6C4" : "#DCEBF3"), diff < 0 ? "#A32B2B" : (soloPlazos ? "#9C4E00" : "#1D5B79"));
                    badgeVence.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(badgeVence, 2);

                    var tbTot = CrearTexto($"Total: {t.Total:C2}", 12.5, FontWeights.SemiBold, "#143628");
                    tbTot.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(tbTot, 3);

                    var tbSaldo = CrearTexto(t.SaldoPendiente.ToString("C2"), 14, FontWeights.ExtraBold, "#A32B2B");
                    tbSaldo.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(tbSaldo, 4);

                    var btnAb = new Button { Content = "Abonar", Style = (Style)FindResource(soloPlazos ? "BotonAmbar" : "BotonVerde"), Height = 30, Padding = new Thickness(14, 0, 14, 0) };
                    btnAb.Click += (_, _) =>
                    {
                        if (!SolicitarAutorizacionAdministrador("Autorizar Abono", $"Autoriza abonar al ticket {t.FolioTicket} de '{prov.Empresa}'.")) return;
                        ticketSel = t;
                        txtTicketInfo.Text = $"Abonando a: {t.FolioTicket} • Saldo: {t.SaldoPendiente:C2}";
                        txtCajaInfo.Text = $"Efectivo en caja: {ObtenerEfectivoCaja():C2}";
                        txtMonto.Text = t.SaldoPendiente.ToString("0.00", CultureInfo.InvariantCulture);
                        txtNota.Clear();
                        panelAbono.Visibility = Visibility.Visible;
                        txtMonto.Focus();
                    };
                    Grid.SetColumn(btnAb, 5);

                    rGrid.Children.Add(spFolio);
                    rGrid.Children.Add(tbConc);
                    rGrid.Children.Add(badgeVence);
                    rGrid.Children.Add(tbTot);
                    rGrid.Children.Add(tbSaldo);
                    rGrid.Children.Add(btnAb);
                    fila.Child = rGrid;
                    stackFilas.Children.Add(fila);
                }
            }

            btnPagar.Click += (_, _) =>
            {
                if (ticketSel == null || !LeerDecimal(txtMonto.Text, out decimal monto) || monto <= 0m || monto > ticketSel.SaldoPendiente)
                {
                    MessageBox.Show("Verifica el monto a abonar.", "Abono a Proveedor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string metodo = ObtenerTextoCombo(cboMetodo, "Efectivo de caja");
                string nota = txtNota.Text.Trim();

                if (metodo == "Dinero externo" && string.IsNullOrWhiteSpace(nota))
                {
                    MessageBox.Show("Anota el origen del dinero externo en la referencia.", "Dato Requerido", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (metodo == "Efectivo de caja")
                {
                    if (monto > ObtenerEfectivoCaja())
                    {
                        MessageBox.Show("Efectivo insuficiente en caja.", "Caja", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    RegistrarSalidaCajaCompatible(prov.Id, monto, $"Pago ticket {ticketSel.FolioTicket} ({prov.Empresa}){(string.IsNullOrEmpty(nota) ? "" : $" - {nota}")}");
                }

                ticketSel.Abonado += monto;
                if (ticketSel.SaldoPendiente <= 0m) ticketSel.FechaLiquidacion = DateTime.Now;

                decimal saldoGlobal = _bitacora.ComprasProveedores.Where(x => x.ProveedorId == prov.Id).Sum(x => x.SaldoPendiente);
                ActualizarSaldoProveedorEnBd(prov.Entidad, saldoGlobal);
                GuardarBitacora();

                ticketSel = null;
                panelAbono.Visibility = Visibility.Collapsed;
                Refrescar();
                CargarProveedores();
                NotificarSincronizacionProveedores();
            };

            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario"), HorizontalAlignment = HorizontalAlignment.Right };
            btnCerrar.Click += (_, _) => dlg.Close();
            Grid.SetRow(btnCerrar, 6);
            grid.Children.Add(btnCerrar);

            Refrescar();
            dlg.Content = EnvolverEnCard(grid, bordeCard, 1.5);
            MostrarDialogoConFondoOpaco(dlg);
        }

        #endregion

        #region Módulo 2: Clientes (Fiados), Lapso Perdido + WhatsApp y Cuenta Detallada

        private void CargarClientes()
        {
            var lista = _repo.ObtenerClientes(true);
            bool cambio = false;

            foreach (var c in lista)
            {
                var tickets = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == c.Id).ToList();
                if (tickets.Count == 0 && c.SaldoActual > 0m)
                {
                    var t = new VentaFiadaClienteTicket
                    {
                        Id = _bitacora.SiguienteIdVentaCliente++,
                        ClienteId = c.Id,
                        FolioTicket = $"FIA-{c.Id:D3}-01",
                        FechaCompra = DateTime.Now,
                        Concepto = "Saldo fiado registrado",
                        Total = c.SaldoActual
                    };
                    _bitacora.VentasFiadasClientes.Add(t);
                    tickets.Add(t);
                    cambio = true;
                }

                decimal saldoReal = tickets.Sum(t => t.SaldoPendiente);
                if (c.SaldoActual != saldoReal)
                {
                    ActualizarSaldoClienteEnBd(c, saldoReal);
                }
            }

            if (cambio) GuardarBitacora();

            _clientes = lista.Select(c =>
            {
                bool activo = c.Activo && !_bitacora.ClientesDadosDeBajaIds.Contains(c.Id);
                var pendientes = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == c.Id && t.SaldoPendiente > 0m).ToList();
                int plazo = _bitacora.PlazoDiasPorClienteId.GetValueOrDefault(c.Id, DiasUmbralLapsoPerdido);
                int maxDias = pendientes.Count > 0 ? pendientes.Max(t => Math.Max(0, (int)(DateTime.Now.Date - t.FechaCompra.Date).TotalDays)) : 0;
                bool lapsoPerdido = pendientes.Any(t => (DateTime.Now.Date - t.FechaCompra.Date).TotalDays >= (t.DiasPlazo > 0 ? t.DiasPlazo : plazo));

                return new ItemClienteUI(c, activo, pendientes.Count, maxDias, plazo, lapsoPerdido);
            }).ToList();

            AplicarFiltroClientes();
        }

        private void AplicarFiltroClientes()
        {
            if (!IsLoaded) return;

            string q = TxtBuscarCliente.Text.Trim().ToLowerInvariant();
            string estado = ObtenerTextoCombo(CboEstadoClientes, "Activos");
            bool soloDeuda = ChkSoloClientesDeuda.IsChecked == true;
            bool soloLapso = _filtroCategoriaCliente == "LAPSO_PERDIDO";

            var filtrados = _clientes.Where(c =>
                (estado == "Todos (Alta / Baja)" || (estado == "Activos" ? c.Activo : !c.Activo)) &&
                (!soloDeuda || c.TieneDeuda) &&
                (!soloLapso || (c.TieneDeuda && c.EnLapsoPerdido)) &&
                (string.IsNullOrEmpty(q) || c.Nombre.ToLowerInvariant().Contains(q) || c.TelefonoTexto.ToLowerInvariant().Contains(q))
            )
            .OrderByDescending(c => c.EnLapsoPerdido)
            .ThenByDescending(c => c.SaldoActual)
            .ThenBy(c => c.Nombre)
            .ToList();

            ListaClientesControl.ItemsSource = filtrados;
            TxtSinClientes.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtResumenClientes.Text = $"{filtrados.Count} clientes • Lapso perdido: {_clientes.Count(c => c.Activo && c.TieneDeuda && c.EnLapsoPerdido)} • Cartera: {filtrados.Sum(c => c.SaldoActual):C2}";
        }

        private void TxtBuscarCliente_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltroClientes();
        private void FiltroClientes_Changed(object sender, RoutedEventArgs e) => AplicarFiltroClientes();
        private void FiltroClientes_SelectionChanged(object sender, SelectionChangedEventArgs e) => AplicarFiltroClientes();
        private void ChipFiltroClientes_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string tag }) { _filtroCategoriaCliente = tag; AplicarFiltroClientes(); }
        }

        private void BtnAbrirAltaCliente_Click(object sender, RoutedEventArgs e)
        {
            if (!SolicitarAutorizacionAdministrador("Alta de Cliente (Fiado)", "Ingresa la clave de Administrador para desbloquear el alta de cliente.")) return;
            LimpiarFormCliente();
            PanelFormularioCliente.Visibility = Visibility.Visible;
            TxtCliNombre.Focus();
        }

        private void BtnCancelarFormCliente_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormCliente();
            PanelFormularioCliente.Visibility = Visibility.Collapsed;
        }

        private void LimpiarFormCliente()
        {
            _clienteEnEdicion = null;
            TxtTituloFormCliente.Text = "Alta de Cliente a Crédito";
            BtnGuardarCliente.Content = "Guardar Cliente";
            TxtCliNombre.Clear();
            TxtCliTel.Clear();
            TxtCliLimite.Text = "500.00";
            TxtCliPlazoDias.Text = DiasUmbralLapsoPerdido.ToString();
        }

        private void BtnGuardarCliente_Click(object sender, RoutedEventArgs e)
        {
            string nombre = TxtCliNombre.Text.Trim();
            if (string.IsNullOrWhiteSpace(nombre))
            {
                MessageBox.Show("El nombre del cliente es obligatorio.", "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!LeerDecimal(TxtCliLimite.Text, out decimal limite) || limite < 0m)
            {
                MessageBox.Show("Ingresa un límite de crédito válido.", "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int plazoDias = int.TryParse(TxtCliPlazoDias.Text.Trim(), out int d) && d > 0 ? d : DiasUmbralLapsoPerdido;
            string tel = TxtCliTel.Text.Trim();
            int cliId;

            if (_clienteEnEdicion == null)
            {
                var res = CrearClienteCompatible(nombre, tel, limite);
                if (!res.Exitoso) { MessageBox.Show(res.Mensaje, "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                cliId = _repo.ObtenerClientes(true).OrderByDescending(x => x.Id).First(x => x.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase)).Id;
            }
            else
            {
                _clienteEnEdicion.Entidad.Nombre = nombre;
                _clienteEnEdicion.Entidad.Telefono = tel;
                _clienteEnEdicion.Entidad.LimiteCredito = limite;
                var res = _repo.ActualizarCliente(_clienteEnEdicion.Entidad);
                if (!res.Exitoso) { MessageBox.Show(res.Mensaje, "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                cliId = _clienteEnEdicion.Id;
            }

            _bitacora.PlazoDiasPorClienteId[cliId] = plazoDias;
            GuardarBitacora();
            BtnCancelarFormCliente_Click(sender, e);
            CargarClientes();
        }

        private void BtnEditarClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;
            if (!SolicitarAutorizacionAdministrador("Editar Cliente", $"Autoriza editar los datos de '{cli.Nombre}'.")) return;

            _clienteEnEdicion = cli;
            TxtTituloFormCliente.Text = $"Editar Cliente: {cli.Nombre}";
            BtnGuardarCliente.Content = "Guardar Cambios";
            TxtCliNombre.Text = cli.Nombre;
            TxtCliTel.Text = cli.Telefono;
            TxtCliLimite.Text = cli.LimiteCredito.ToString("0.00", CultureInfo.InvariantCulture);
            TxtCliPlazoDias.Text = cli.DiasPlazoCredito.ToString();
            PanelFormularioCliente.Visibility = Visibility.Visible;
        }

        private void BtnToggleBajaClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;
            if (!SolicitarAutorizacionAdministrador(cli.Activo ? "Dar de Baja Cliente" : "Reactivar Cliente", $"Autoriza cambiar el estatus de '{cli.Nombre}'.")) return;

            bool nuevoEstado = !cli.Activo;
            var res = _repo.CambiarEstadoCliente(cli.Id, nuevoEstado);
            if (!res.Exitoso) { MessageBox.Show(res.Mensaje, "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

            if (nuevoEstado) _bitacora.ClientesDadosDeBajaIds.Remove(cli.Id);
            else _bitacora.ClientesDadosDeBajaIds.Add(cli.Id);

            GuardarBitacora();
            CargarClientes();
        }

        private void BtnAbrirAbonoClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;
            if (!SolicitarAutorizacionAdministrador("Registrar Abono de Cliente", $"Autoriza abonar a un ticket pendiente de '{cli.Nombre}'.")) return;

            var pendientes = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == cli.Id && t.SaldoPendiente > 0m).OrderBy(t => t.FechaCompra).ToList();
            if (pendientes.Count == 0)
            {
                MessageBox.Show($"'{cli.Nombre}' no tiene tickets pendientes.", "Clientes", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = CrearVentanaBase($"Abonar por Ticket — {cli.Nombre}", 880, 580, "#F1F5F1", true);
            var grid = CrearGridFilas(GridLength.Auto, new GridLength(12), GridLength.Auto, new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);

            var header = new DockPanel { LastChildFill = false };
            header.Children.Add(CrearTexto($"Abonar por Ticket — {cli.Nombre}", 18.5, FontWeights.ExtraBold, "#143628"));
            var badgeDeuda = CrearBadge($"Deuda Total: {cli.SaldoActual:C2}", "#FAD9D9", "#A32B2B");
            DockPanel.SetDock(badgeDeuda, Dock.Right);
            header.Children.Add(badgeDeuda);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            VentaFiadaClienteTicket ticketSel = pendientes[0];
            var panelCap = new Border { Background = BrushHex("#F2F8FB"), BorderBrush = BrushHex("#1D5B79"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(11), Padding = new Thickness(14) };
            var stackCap = new StackPanel();
            var txtSel = CrearTexto($"Ticket seleccionado: {ticketSel.FolioTicket} • Saldo: {ticketSel.SaldoPendiente:C2}", 13, FontWeights.Bold, "#1D5B79", new Thickness(0, 0, 0, 8));
            stackCap.Children.Add(txtSel);

            var gCap = CrearGridColumnas(new GridLength(160), new GridLength(12), new GridLength(175), new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);
            var txtMonto = new TextBox { Style = (Style)FindResource("CampoTexto"), Text = ticketSel.SaldoPendiente.ToString("0.00", CultureInfo.InvariantCulture), FontWeight = FontWeights.Bold };
            var cboMetodo = new ComboBox { Height = 38, SelectedIndex = 0 };
            cboMetodo.Items.Add(new ComboBoxItem { Content = "Efectivo" });
            cboMetodo.Items.Add(new ComboBoxItem { Content = "Transferencia" });
            var txtNota = new TextBox { Style = (Style)FindResource("CampoTexto") };
            var btnAplicar = new Button { Content = "Aplicar Abono", Style = (Style)FindResource("BotonVerde"), VerticalAlignment = VerticalAlignment.Bottom };

            AgregarCampoGrid(gCap, 0, "Monto ($) *:", txtMonto);
            AgregarCampoGrid(gCap, 2, "Método:", cboMetodo);
            AgregarCampoGrid(gCap, 4, "Nota:", txtNota);
            Grid.SetColumn(btnAplicar, 6);
            gCap.Children.Add(btnAplicar);
            stackCap.Children.Add(gCap);
            panelCap.Child = stackCap;
            Grid.SetRow(panelCap, 2);
            grid.Children.Add(panelCap);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stackList = new StackPanel();
            scroll.Content = stackList;
            Grid.SetRow(scroll, 4);
            grid.Children.Add(scroll);

            void Refrescar()
            {
                stackList.Children.Clear();
                var act = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == cli.Id && t.SaldoPendiente > 0m).OrderBy(t => t.FechaCompra).ToList();
                ((TextBlock)badgeDeuda.Child).Text = $"Deuda Total: {act.Sum(t => t.SaldoPendiente):C2}";

                foreach (var t in act)
                {
                    int dias = Math.Max(0, (int)(DateTime.Now.Date - t.FechaCompra.Date).TotalDays);
                    var card = new Border { Background = Brushes.White, BorderBrush = BrushHex("#E5A3A3"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 7), Cursor = Cursors.Hand };
                    var rG = CrearGridColumnas(new GridLength(150), new GridLength(1, GridUnitType.Star), new GridLength(145), new GridLength(115), GridLength.Auto);
                    rG.Children.Add(Col(CrearTexto($"{t.FolioTicket} ({t.FechaCompra:dd/MM/yyyy})", 12.5, FontWeights.Bold, "#1D5B79"), 0));
                    rG.Children.Add(Col(CrearTexto(t.Concepto, 12.5, FontWeights.Normal, "#143628"), 1));
                    rG.Children.Add(Col(CrearTexto($"{dias} días de atraso", 12, FontWeights.Bold, "#9C4E00"), 2));
                    rG.Children.Add(Col(CrearTexto(t.SaldoPendiente.ToString("C2"), 13.5, FontWeights.ExtraBold, "#A32B2B"), 3));

                    var btnSel = new Button { Content = "Seleccionar", Style = (Style)FindResource("BotonFilaMini") };
                    btnSel.Click += (_, _) =>
                    {
                        ticketSel = t;
                        txtSel.Text = $"Ticket seleccionado: {t.FolioTicket} • Saldo: {t.SaldoPendiente:C2}";
                        txtMonto.Text = t.SaldoPendiente.ToString("0.00", CultureInfo.InvariantCulture);
                    };
                    rG.Children.Add(Col(btnSel, 4));
                    card.Child = rG;
                    stackList.Children.Add(card);
                }
            }

            btnAplicar.Click += (_, _) =>
            {
                if (!LeerDecimal(txtMonto.Text, out decimal abono) || abono <= 0m || abono > ticketSel.SaldoPendiente)
                {
                    MessageBox.Show("Monto inválido o mayor al saldo del ticket.", "Abono", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                RegistrarAbonoClienteCompatible(cli.Id, abono, $"Abono ticket {ticketSel.FolioTicket} ({ObtenerTextoCombo(cboMetodo, "Efectivo")})");

                ticketSel.Abonado += abono;
                if (ticketSel.SaldoPendiente <= 0m) ticketSel.FechaPagoFinal = DateTime.Now;

                decimal saldoCli = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == cli.Id).Sum(t => t.SaldoPendiente);
                ActualizarSaldoClienteEnBd(cli.Entidad, saldoCli);
                GuardarBitacora();

                var sig = _bitacora.VentasFiadasClientes.FirstOrDefault(t => t.ClienteId == cli.Id && t.SaldoPendiente > 0m);
                if (sig != null)
                {
                    ticketSel = sig;
                    txtSel.Text = $"Ticket seleccionado: {ticketSel.FolioTicket} • Saldo: {ticketSel.SaldoPendiente:C2}";
                    txtMonto.Text = ticketSel.SaldoPendiente.ToString("0.00", CultureInfo.InvariantCulture);
                }

                Refrescar();
                CargarClientes();
                SincronizacionPosService.NotificarVentasTurnoActualizadas();
            };

            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario"), HorizontalAlignment = HorizontalAlignment.Right };
            btnCerrar.Click += (_, _) => dlg.Close();
            Grid.SetRow(btnCerrar, 6);
            grid.Children.Add(btnCerrar);

            Refrescar();
            dlg.Content = EnvolverEnCard(grid, "#CEDCD0", 1.5);
            MostrarDialogoConFondoOpaco(dlg);
        }

        private void BtnEstadoCuentaClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;
            if (!SolicitarAutorizacionAdministrador("Estado de Cuenta Detallado", $"Autoriza consultar los tickets y tiempos de pago de '{cli.Nombre}'.")) return;

            var dlg = CrearVentanaBase($"Cuenta Detallada — {cli.Nombre}", 1040, 640, "#F1F5F1", true);
            var grid = CrearGridFilas(GridLength.Auto, new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);

            var header = new DockPanel { LastChildFill = false };
            var izq = new StackPanel();
            izq.Children.Add(CrearTexto($"Estado de Cuenta — {cli.Nombre}", 19, FontWeights.ExtraBold, "#143628"));
            izq.Children.Add(CrearTexto("Desglose por ticket mostrando los días exactos transcurridos desde la compra hasta su pago", 12, FontWeights.Normal, "#1D5B79", new Thickness(0, 3, 0, 0)));
            DockPanel.SetDock(izq, Dock.Left);
            header.Children.Add(izq);

            var badgeDeuda = CrearBadge($"Deuda: {cli.SaldoActual:C2} / Límite: {cli.LimiteCredito:C2}", cli.TieneDeuda ? "#FAD9D9" : "#DCE6DE", cli.TieneDeuda ? "#A32B2B" : "#166D3B");
            DockPanel.SetDock(badgeDeuda, Dock.Right);
            header.Children.Add(badgeDeuda);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var cont = new Border { Background = BrushHex("#F7FAF7"), BorderBrush = BrushHex("#CEDCD0"), BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(11), Padding = new Thickness(12) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();
            scroll.Content = stack;
            cont.Child = scroll;
            Grid.SetRow(cont, 2);
            grid.Children.Add(cont);

            var tickets = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == cli.Id).OrderByDescending(t => t.SaldoPendiente > 0m).ThenByDescending(t => t.FechaCompra).ToList();
            foreach (var t in tickets)
            {
                bool pendiente = t.SaldoPendiente > 0m;
                DateTime fin = pendiente ? DateTime.Now : (t.FechaPagoFinal ?? DateTime.Now);
                int dias = Math.Max(0, (int)(fin.Date - t.FechaCompra.Date).TotalDays);
                string textoDias = pendiente ? $"{dias} días sin liquidar (hasta hoy)" : $"Pagado en {dias} {(dias == 1 ? "día" : "días")}";

                var card = new Border { Background = Brushes.White, BorderBrush = BrushHex(pendiente ? "#E5A3A3" : "#CEDCD0"), BorderThickness = new Thickness(pendiente ? 1.5 : 1), CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 7) };
                var rG = CrearGridColumnas(new GridLength(145), new GridLength(1.2, GridUnitType.Star), new GridLength(130), new GridLength(130), new GridLength(200), new GridLength(110));
                rG.Children.Add(Col(CrearTexto(t.FolioTicket, 13, FontWeights.Bold, "#1D5B79"), 0));
                rG.Children.Add(Col(CrearTexto(t.Concepto, 12.5, FontWeights.Normal, "#143628"), 1));
                rG.Children.Add(Col(CrearTexto($"Compra: {t.FechaCompra:dd/MM/yyyy}", 11.5, FontWeights.Normal, "#4A665A"), 2));
                rG.Children.Add(Col(CrearTexto(pendiente ? "Pago: Pendiente" : $"Pago: {t.FechaPagoFinal:dd/MM/yyyy}", 11.5, FontWeights.SemiBold, pendiente ? "#A32B2B" : "#166D3B"), 3));
                rG.Children.Add(Col(CrearBadge(textoDias, pendiente ? "#FAD9D9" : "#DCE6DE", pendiente ? "#A32B2B" : "#166D3B"), 4));
                rG.Children.Add(Col(CrearTexto(pendiente ? t.SaldoPendiente.ToString("C2") : $"Pagado ({t.Total:C2})", 12.5, FontWeights.ExtraBold, pendiente ? "#A32B2B" : "#166D3B"), 5));
                card.Child = rG;
                stack.Children.Add(card);
            }

            var footer = new DockPanel { LastChildFill = false };
            if (cli.TieneDeuda)
            {
                var btnWa = new Button { Content = "Recordar por WhatsApp", Style = (Style)FindResource("BotonVerde") };
                btnWa.Click += (_, _) => EnviarRecordatorioWhatsApp(cli);
                DockPanel.SetDock(btnWa, Dock.Left);
                footer.Children.Add(btnWa);
            }
            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario") };
            btnCerrar.Click += (_, _) => dlg.Close();
            DockPanel.SetDock(btnCerrar, Dock.Right);
            footer.Children.Add(btnCerrar);
            Grid.SetRow(footer, 4);
            grid.Children.Add(footer);

            dlg.Content = EnvolverEnCard(grid, "#CEDCD0", 1.5);
            MostrarDialogoConFondoOpaco(dlg);
        }

        private void BtnAbrirLapsoPerdido_Click(object sender, RoutedEventArgs e)
        {
            var vencidos = _clientes.Where(c => c.Activo && c.TieneDeuda && c.EnLapsoPerdido).OrderByDescending(c => c.MaxDiasAtraso).ToList();
            var dlg = CrearVentanaBase("Lapso Perdido — Clientes con Adeudos Vencidos", 980, 600, "#FAF3EA", true);
            var grid = CrearGridFilas(GridLength.Auto, new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);

            var header = new DockPanel { LastChildFill = false };
            header.Children.Add(CrearTexto("Lapso Perdido • Recuperación de Cartera", 19, FontWeights.ExtraBold, "#9C4E00"));
            var badge = CrearBadge($"{vencidos.Count} clientes • Total: {vencidos.Sum(c => c.SaldoActual):C2}", "#FAD9D9", "#A32B2B");
            DockPanel.SetDock(badge, Dock.Right);
            header.Children.Add(badge);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var cont = new Border { Background = BrushHex("#FDF3E7"), BorderBrush = BrushHex("#E6B87A"), BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(11), Padding = new Thickness(12) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();
            scroll.Content = stack;
            cont.Child = scroll;
            Grid.SetRow(cont, 2);
            grid.Children.Add(cont);

            if (vencidos.Count == 0)
            {
                stack.Children.Add(CrearTexto("No hay clientes en Lapso Perdido actualmente.", 14, FontWeights.Bold, "#166D3B", new Thickness(0, 36, 0, 0), false, HorizontalAlignment.Center));
            }
            else
            {
                foreach (var c in vencidos)
                {
                    var card = new Border { Background = Brushes.White, BorderBrush = BrushHex("#E5A3A3"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8) };
                    var rG = CrearGridColumnas(new GridLength(1.4, GridUnitType.Star), new GridLength(140), new GridLength(150), new GridLength(125), GridLength.Auto);
                    rG.Children.Add(Col(CrearTexto(c.Nombre, 14, FontWeights.ExtraBold, "#143628"), 0));
                    rG.Children.Add(Col(CrearTexto(c.TelefonoTexto, 12.5, FontWeights.Normal, "#4A665A"), 1));
                    rG.Children.Add(Col(CrearBadge($"{c.MaxDiasAtraso} días de atraso", "#FAD9D9", "#A32B2B"), 2));
                    rG.Children.Add(Col(CrearTexto(c.SaldoActual.ToString("C2"), 14, FontWeights.ExtraBold, "#A32B2B"), 3));

                    var btnWa = new Button { Content = "Recordar por WhatsApp", Style = (Style)FindResource("BotonVerde"), Height = 32 };
                    btnWa.Click += (_, _) => EnviarRecordatorioWhatsApp(c);
                    rG.Children.Add(Col(btnWa, 4));
                    card.Child = rG;
                    stack.Children.Add(card);
                }
            }

            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario"), HorizontalAlignment = HorizontalAlignment.Right };
            btnCerrar.Click += (_, _) => dlg.Close();
            Grid.SetRow(btnCerrar, 4);
            grid.Children.Add(btnCerrar);

            dlg.Content = EnvolverEnCard(grid, "#E6B87A", 1.5);
            MostrarDialogoConFondoOpaco(dlg);
        }

        private void BtnRecordarWhatsAppClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ItemClienteUI cli }) EnviarRecordatorioWhatsApp(cli);
        }

        private void EnviarRecordatorioWhatsApp(ItemClienteUI cli)
        {
            string tel = new((cli.Telefono ?? "").Where(char.IsDigit).ToArray());
            if (tel.Length < 10)
            {
                MessageBox.Show($"'{cli.Nombre}' no tiene un teléfono a 10 dígitos registrado.", "WhatsApp", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (tel.Length == 10) tel = "52" + tel;

            var pendientes = _bitacora.VentasFiadasClientes.Where(t => t.ClienteId == cli.Id && t.SaldoPendiente > 0m).ToList();
            string folios = pendientes.Count > 0 ? string.Join(", ", pendientes.Select(t => $"{t.FolioTicket} ({t.SaldoPendiente:C2})")) : "Cuenta pendiente";
            int dias = pendientes.Count > 0 ? pendientes.Max(t => Math.Max(0, (int)(DateTime.Now.Date - t.FechaCompra.Date).TotalDays)) : cli.MaxDiasAtraso;

            var sb = new StringBuilder();
            sb.AppendLine($"Hola *{cli.Nombre}*, esperamos que estés muy bien.");
            sb.AppendLine("Te compartimos un recordatorio cordial sobre tu saldo pendiente en nuestra tienda:");
            sb.AppendLine($"• *Folio(s):* {folios}");
            sb.AppendLine($"• *Días transcurridos:* {dias} días");
            sb.AppendLine($"• *Saldo total a liquidar:* {cli.SaldoActual:C2}");
            sb.Append("Quedamos a tus órdenes cuando gustes pasar a abonar o liquidar. ¡Gracias por tu preferencia!");

            string url = $"https://wa.me/{tel}?text={Uri.EscapeDataString(sb.ToString())}";
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch
            {
                Clipboard.SetText(sb.ToString());
                MessageBox.Show("Mensaje copiado al portapapeles para enviar por WhatsApp.", "WhatsApp", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        #endregion

        #region Módulo 3: Control de Envases (Unificado)

        private void CargarDeudasEnvases()
        {
            _deudasEnvases = _bitacora.DeudasEnvasesClientes
                .Where(d => d.Activo && !d.EstaDadoDeBaja)
                .Select(d => new ItemDeudaEnvaseUI(d))
                .OrderByDescending(d => d.TienePendiente)
                .ThenByDescending(d => d.Fecha)
                .ToList();

            AplicarFiltroEnvases();
        }

        private void AplicarFiltroEnvases()
        {
            if (!IsLoaded) return;

            string q = TxtBuscarEnvase.Text.Trim().ToLowerInvariant();
            string estado = ObtenerTextoCombo(CboEstadoEnvases, "Pendientes");

            var filtrados = _deudasEnvases.Where(d =>
                (estado == "Todos" || (estado == "Pendientes" && d.TienePendiente) || (estado == "Liquidados / Devueltos" && !d.TienePendiente)) &&
                (string.IsNullOrEmpty(q) || d.ClienteNombre.ToLowerInvariant().Contains(q) || d.EnvaseNombre.ToLowerInvariant().Contains(q) || d.FolioTicket.ToLowerInvariant().Contains(q))
            ).ToList();

            ListaDeudasEnvasesControl.ItemsSource = filtrados;
            TxtSinEnvasesDebidos.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtTotalVaciosTienda.Text = $"{_deudasEnvases.Where(d => d.TienePendiente).Sum(d => d.PiezasPendientes):0.##} pzas";
            TxtValorTotalDepositos.Text = _deudasEnvases.Where(d => d.TienePendiente).Sum(d => d.ValorAcumulado).ToString("C2");
        }

        private void TxtBuscarEnvase_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltroEnvases();
        private void FiltroEnvases_SelectionChanged(object sender, SelectionChangedEventArgs e) => AplicarFiltroEnvases();

        private void BtnAbrirAltaEnvase_Click(object sender, RoutedEventArgs e)
        {
            if (!SolicitarAutorizacionAdministrador("Registrar Envase Retornable", "Autoriza desbloquear el registro de envases retornables.")) return;
            LimpiarFormEnvase();
            PanelFormularioEnvase.Visibility = Visibility.Visible;
            TxtEnvCliente.Focus();
        }

        private void BtnCancelarFormEnvase_Click(object sender, RoutedEventArgs e)
        {
            LimpiarFormEnvase();
            PanelFormularioEnvase.Visibility = Visibility.Collapsed;
        }

        private void LimpiarFormEnvase()
        {
            _envaseEnEdicion = null;
            TxtTituloFormEnvase.Text = "Registro de Envase Retornable";
            BtnGuardarEnvase.Content = "Guardar Registro";
            TxtEnvCliente.Clear();
            TxtEnvNombre.Clear();
            TxtEnvDescripcion.Clear();
            TxtEnvCantidad.Text = "1";
            TxtEnvPrecioDeposito.Text = "10.00";
        }

        private void BtnGuardarEnvase_Click(object sender, RoutedEventArgs e)
        {
            string cli = TxtEnvCliente.Text.Trim();
            string env = TxtEnvNombre.Text.Trim();
            if (string.IsNullOrWhiteSpace(cli) || string.IsNullOrWhiteSpace(env))
            {
                MessageBox.Show("Cliente y Envase son obligatorios.", "Envases", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!LeerDecimal(TxtEnvCantidad.Text, out decimal cant) || cant <= 0m || !LeerDecimal(TxtEnvPrecioDeposito.Text, out decimal precio) || precio < 0m)
            {
                MessageBox.Show("Verifica cantidad y precio de depósito.", "Envases", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_envaseEnEdicion == null)
            {
                RegistrarDeudaEnvaseCliente(0, cli, null, 0, env, TxtEnvDescripcion.Text.Trim(), precio, cant);
                var recargada = CargarBitacora();
                _bitacora.DeudasEnvasesClientes.Clear();
                _bitacora.DeudasEnvasesClientes.AddRange(recargada.DeudasEnvasesClientes);
                _bitacora.SiguienteIdDeudaEnvase = recargada.SiguienteIdDeudaEnvase;
                _bitacora.SiguienteIdMovimientoEnvase = recargada.SiguienteIdMovimientoEnvase;
            }
            else
            {
                _envaseEnEdicion.Registro.ClienteNombre = cli;
                _envaseEnEdicion.Registro.EnvaseNombre = env;
                _envaseEnEdicion.Registro.Descripcion = TxtEnvDescripcion.Text.Trim();
                _envaseEnEdicion.Registro.CantidadDebida = cant;
                _envaseEnEdicion.Registro.PrecioDeposito = precio;
                GuardarBitacora();
            }

            BtnCancelarFormEnvase_Click(sender, e);
            CargarDeudasEnvases();
            DeudasEnvasesActualizadas?.Invoke();
        }

        private void BtnAbonarDevolverEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemDeudaEnvaseUI item }) return;
            if (!SolicitarAutorizacionAdministrador("Abonar / Devolver Envase", $"Autoriza registrar devolución o pago de '{item.EnvaseNombre}' ({item.ClienteNombre}).")) return;
            if (!item.TienePendiente) { MessageBox.Show("Este envase ya está liquidado.", "Envases", MessageBoxButton.OK, MessageBoxImage.Information); return; }

            var dlg = CrearVentanaBase($"Abonar / Devolver — {item.EnvaseNombre}", 480, 0, "#F1F5F1", false);
            var stack = new StackPanel();
            stack.Children.Add(CrearTexto($"{item.EnvaseNombre} — {item.ClienteNombre}", 17.5, FontWeights.ExtraBold, "#143628"));
            stack.Children.Add(CrearBadge($"Pendiente: {item.PiezasPendientes:0.##} pzas • Depósito: {item.ValorAcumulado:C2}", "#FDE6C4", "#9C4E00", new Thickness(0, 8, 0, 14)));

            var cboTipo = new ComboBox { Height = 38, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 12) };
            cboTipo.Items.Add(new ComboBoxItem { Content = "Devolución física de envases (Piezas)" });
            cboTipo.Items.Add(new ComboBoxItem { Content = "Pago en efectivo del depósito ($)" });
            stack.Children.Add(cboTipo);

            var txtVal = new TextBox { Style = (Style)FindResource("CampoTexto"), Text = item.PiezasPendientes.ToString("0.##", CultureInfo.InvariantCulture), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) };
            cboTipo.SelectionChanged += (_, _) => txtVal.Text = cboTipo.SelectedIndex == 0 ? item.PiezasPendientes.ToString("0.##", CultureInfo.InvariantCulture) : item.ValorAcumulado.ToString("0.00", CultureInfo.InvariantCulture);
            stack.Children.Add(txtVal);

            var txtNota = new TextBox { Style = (Style)FindResource("CampoTexto") };
            stack.Children.Add(txtNota);

            var btnCancel = new Button { Content = "Cancelar", Style = (Style)FindResource("BotonRojoCancelar"), Margin = new Thickness(0, 0, 10, 0) };
            var btnOk = new Button { Content = "Confirmar", Style = (Style)FindResource("BotonVerde") };
            btnCancel.Click += (_, _) => dlg.Close();
            btnOk.Click += (_, _) =>
            {
                if (!LeerDecimal(txtVal.Text, out decimal val) || val <= 0m) return;
                if (cboTipo.SelectedIndex == 0)
                {
                    if (val > item.PiezasPendientes) { MessageBox.Show("Supera las piezas pendientes.", "Envases", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    item.Registro.CantidadDevuelta += val;
                    item.Registro.Movimientos.Add(new MovimientoEnvaseRegistro { Id = _bitacora.SiguienteIdMovimientoEnvase++, Fecha = DateTime.Now, TipoMovimiento = "Devolución física", PiezasAfectadas = val, MontoAfectado = Math.Round(val * item.PrecioDeposito, 2), Nota = txtNota.Text.Trim() });
                }
                else
                {
                    if (val > item.ValorAcumulado) { MessageBox.Show("Supera el depósito pendiente.", "Envases", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    item.Registro.AbonadoEfectivo += val;
                    item.Registro.Movimientos.Add(new MovimientoEnvaseRegistro { Id = _bitacora.SiguienteIdMovimientoEnvase++, Fecha = DateTime.Now, TipoMovimiento = "Pago de depósito", PiezasAfectadas = item.PrecioDeposito > 0 ? Math.Round(val / item.PrecioDeposito, 2) : 0, MontoAfectado = val, Nota = txtNota.Text.Trim() });
                }

                GuardarBitacora();
                CargarDeudasEnvases();
                DeudasEnvasesActualizadas?.Invoke();
                dlg.Close();
            };

            var botones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            botones.Children.Add(btnCancel);
            botones.Children.Add(btnOk);
            stack.Children.Add(botones);

            dlg.Content = EnvolverEnCard(stack, "#1D5B79", 1.6);
            MostrarDialogoConFondoOpaco(dlg);
        }

        private void BtnCuentaEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemDeudaEnvaseUI item }) return;
            if (!SolicitarAutorizacionAdministrador("Cuenta de Envases", $"Autoriza consultar los movimientos de '{item.EnvaseNombre}'.")) return;

            var dlg = CrearVentanaBase($"Cuenta de Envases — {item.EnvaseNombre}", 820, 520, "#F1F5F1", true);
            var grid = CrearGridFilas(GridLength.Auto, new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto);

            grid.Children.Add(CrearTexto($"{item.EnvaseNombre} ({item.ClienteNombre}) • Folio: {item.FolioTicket}", 17.5, FontWeights.ExtraBold, "#143628"));

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel();
            foreach (var m in item.Registro.Movimientos.OrderByDescending(x => x.Fecha))
            {
                var c = new Border { Background = BrushHex("#F7FAF7"), BorderBrush = BrushHex("#CEDCD0"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6) };
                var rG = CrearGridColumnas(new GridLength(145), new GridLength(180), new GridLength(1, GridUnitType.Star), new GridLength(100), new GridLength(100));
                rG.Children.Add(Col(CrearTexto(m.Fecha.ToString("dd/MM/yyyy HH:mm"), 12, FontWeights.Normal, "#143628"), 0));
                rG.Children.Add(Col(CrearTexto(m.TipoMovimiento, 12, FontWeights.Bold, "#1D5B79"), 1));
                rG.Children.Add(Col(CrearTexto(m.Nota, 12, FontWeights.Normal, "#4A665A"), 2));
                rG.Children.Add(Col(CrearTexto($"{m.PiezasAfectadas:0.##} pzas", 12, FontWeights.Bold, "#143628"), 3));
                rG.Children.Add(Col(CrearTexto(m.MontoAfectado.ToString("C2"), 12, FontWeights.Bold, "#166D3B"), 4));
                c.Child = rG;
                stack.Children.Add(c);
            }
            scroll.Content = stack;
            Grid.SetRow(scroll, 2);
            grid.Children.Add(scroll);

            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario"), HorizontalAlignment = HorizontalAlignment.Right };
            btnCerrar.Click += (_, _) => dlg.Close();
            Grid.SetRow(btnCerrar, 4);
            grid.Children.Add(btnCerrar);

            dlg.Content = EnvolverEnCard(grid, "#CEDCD0", 1.5);
            MostrarDialogoConFondoOpaco(dlg);
        }

        private void BtnEditarEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemDeudaEnvaseUI item }) return;
            if (!SolicitarAutorizacionAdministrador("Editar Envase", $"Autoriza editar '{item.EnvaseNombre}'.")) return;

            _envaseEnEdicion = item;
            TxtTituloFormEnvase.Text = $"Editar Envase: {item.EnvaseNombre}";
            BtnGuardarEnvase.Content = "Guardar Cambios";
            TxtEnvCliente.Text = item.ClienteNombre;
            TxtEnvNombre.Text = item.EnvaseNombre;
            TxtEnvDescripcion.Text = item.Descripcion;
            TxtEnvCantidad.Text = item.Registro.CantidadDebida.ToString("0.##", CultureInfo.InvariantCulture);
            TxtEnvPrecioDeposito.Text = item.PrecioDeposito.ToString("0.00", CultureInfo.InvariantCulture);
            PanelFormularioEnvase.Visibility = Visibility.Visible;
        }

        private void BtnBajaEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemDeudaEnvaseUI item }) return;
            if (!SolicitarAutorizacionAdministrador("Dar de Baja Envase", $"Autoriza dar de baja '{item.EnvaseNombre}' ({item.ClienteNombre}).")) return;

            item.Registro.EstaDadoDeBaja = true;
            item.Registro.Activo = false;
            GuardarBitacora();
            CargarDeudasEnvases();
            DeudasEnvasesActualizadas?.Invoke();
        }

        #endregion

        #region Adaptadores Seguros a Repositorios / Servicios MiPOS

        private (bool Exitoso, string Mensaje) CrearProveedorCompatible(string empresa, string contacto, string tel, decimal saldo)
        {
            var m4 = _repo.GetType().GetMethod("CrearProveedor", new[] { typeof(string), typeof(string), typeof(string), typeof(decimal) });
            if (m4 != null) return ((bool, string))m4.Invoke(_repo, new object[] { empresa, contacto, tel, saldo })!;

            var m3 = _repo.GetType().GetMethod("CrearProveedor", new[] { typeof(string), typeof(string), typeof(string) });
            if (m3 != null) return ((bool, string))m3.Invoke(_repo, new object[] { empresa, contacto, tel })!;

            return (false, "No se encontró el método CrearProveedor en el repositorio.");
        }

        private (bool Exitoso, string Mensaje) CrearClienteCompatible(string nombre, string tel, decimal limite)
        {
            var m3 = _repo.GetType().GetMethod("CrearCliente", new[] { typeof(string), typeof(string), typeof(decimal) });
            if (m3 != null) return ((bool, string))m3.Invoke(_repo, new object[] { nombre, tel, limite })!;

            var m4 = _repo.GetType().GetMethod("CrearCliente", new[] { typeof(string), typeof(string), typeof(decimal), typeof(decimal) });
            if (m4 != null) return ((bool, string))m4.Invoke(_repo, new object[] { nombre, tel, limite, 0m })!;

            return (false, "No se encontró el método CrearCliente en el repositorio.");
        }

        private void ActualizarSaldoProveedorEnBd(Proveedor p, decimal nuevoSaldo)
        {
            p.SaldoPendiente = nuevoSaldo;
            var m = _repo.GetType().GetMethod("EstablecerSaldoPendienteProveedor") ?? _repo.GetType().GetMethod("ActualizarSaldoProveedor");
            if (m != null)
            {
                m.Invoke(_repo, new object[] { p.Id, nuevoSaldo });
                return;
            }
            _repo.ActualizarProveedor(p);
        }

        private void ActualizarSaldoClienteEnBd(Cliente c, decimal nuevoSaldo)
        {
            c.SaldoActual = nuevoSaldo;
            var m = _repo.GetType().GetMethod("EstablecerSaldoCliente") ?? _repo.GetType().GetMethod("ActualizarSaldoCliente");
            if (m != null)
            {
                m.Invoke(_repo, new object[] { c.Id, nuevoSaldo });
                return;
            }
            _repo.ActualizarCliente(c);
        }

        private void RegistrarSalidaCajaCompatible(int proveedorId, decimal monto, string concepto)
        {
            var mRepo = _repo.GetType().GetMethod("RegistrarPagoProveedor");
            if (mRepo != null)
            {
                mRepo.Invoke(_repo, new object[] { proveedorId, monto, concepto });
                return;
            }

            var mVentas = _repoVentas.GetType().GetMethod("RegistrarMovimientoCaja") ?? _repoVentas.GetType().GetMethod("RegistrarSalidaEfectivo");
            if (mVentas != null && mVentas.GetParameters().Length == 2)
            {
                mVentas.Invoke(_repoVentas, new object[] { monto, concepto });
            }
        }

        private void RegistrarAbonoClienteCompatible(int clienteId, decimal abono, string concepto)
        {
            var mRepo = _repo.GetType().GetMethod("RegistrarAbonoCliente");
            if (mRepo != null)
            {
                mRepo.Invoke(_repo, new object[] { clienteId, abono, concepto });
            }
        }

        private static void NotificarSincronizacionProveedores()
        {
            var m = typeof(SincronizacionPosService).GetMethod("NotificarProveedoresActualizados", BindingFlags.Public | BindingFlags.Static)
                 ?? typeof(SincronizacionPosService).GetMethod("NotificarVentasTurnoActualizadas", BindingFlags.Public | BindingFlags.Static);
            m?.Invoke(null, null);
        }

        private static void SuscribirEventoSincronizacion(string nombreEvento, Action handler)
        {
            var ev = typeof(SincronizacionPosService).GetEvent(nombreEvento, BindingFlags.Public | BindingFlags.Static);
            ev?.AddEventHandler(null, handler);
        }

        #endregion

        #region Helpers Compactos de UI, Caja y JSON

        private Window CrearVentanaBase(string titulo, double w, double h, string bg, bool redimensionable) => new()
        {
            Title = titulo,
            Width = w,
            Height = h > 0 ? h : double.NaN,
            SizeToContent = h > 0 ? SizeToContent.Manual : SizeToContent.Height,
            ResizeMode = redimensionable ? ResizeMode.CanResize : ResizeMode.NoResize,
            Background = BrushHex(bg),
            FontFamily = FontFamily
        };

        private static Border EnvolverEnCard(UIElement contenido, string hexBorde, double grosor) => new()
        {
            Margin = new Thickness(16),
            Padding = new Thickness(20),
            Background = Brushes.White,
            BorderBrush = BrushHex(hexBorde),
            BorderThickness = new Thickness(grosor),
            CornerRadius = new CornerRadius(14),
            Child = contenido
        };

        private static SolidColorBrush BrushHex(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            if (b.CanFreeze) b.Freeze();
            return b;
        }

        private static TextBlock CrearTexto(string txt, double size, FontWeight weight, string hexColor, Thickness margin = default, bool wrap = false, HorizontalAlignment align = HorizontalAlignment.Left) => new()
        {
            Text = txt,
            FontSize = size,
            FontWeight = weight,
            Foreground = BrushHex(hexColor),
            Margin = margin,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            HorizontalAlignment = align
        };

        private static Border CrearBadge(string txt, string hexBg, string hexFg, Thickness margin = default) => new()
        {
            Background = BrushHex(hexBg),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = margin,
            Child = CrearTexto(txt, 11.5, FontWeights.Bold, hexFg)
        };

        private static Grid CrearGridFilas(params GridLength[] alturas)
        {
            var g = new Grid();
            foreach (var h in alturas) g.RowDefinitions.Add(new RowDefinition { Height = h });
            return g;
        }

        private static Grid CrearGridColumnas(params GridLength[] anchos)
        {
            var g = new Grid();
            foreach (var w in anchos) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            return g;
        }

        private static UIElement Col(UIElement el, int col)
        {
            Grid.SetColumn(el, col);
            return el;
        }

        private static void AgregarCampoGrid(Grid g, int col, string label, UIElement control)
        {
            var sp = new StackPanel();
            sp.Children.Add(CrearTexto(label, 12, FontWeights.Bold, "#143628", new Thickness(0, 0, 0, 5)));
            sp.Children.Add(control);
            Grid.SetColumn(sp, col);
            g.Children.Add(sp);
        }

       private decimal ObtenerEfectivoCaja()
        {
            try
            {
                object? turno = null;
                foreach (var repoObj in new object[] { _repoVentas, _repo })
                {
                    var metodo = repoObj.GetType()
                        .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m => m.GetParameters().Length == 0 &&
                                             (m.Name.Contains("Turno", StringComparison.OrdinalIgnoreCase) ||
                                              m.Name.Contains("Corte", StringComparison.OrdinalIgnoreCase) ||
                                              m.Name.Contains("Caja", StringComparison.OrdinalIgnoreCase)));
                    if (metodo != null)
                    {
                        var res = metodo.Invoke(repoObj, null);
                        if (res is decimal dec) return Math.Max(0m, dec);
                        if (res != null) { turno = res; break; }
                    }
                }

                if (turno == null) return 0m;

                decimal directo = LeerProp<decimal>(turno, "EfectivoEnCaja");
                if (directo > 0m) return directo;

                decimal fondo = LeerProp<decimal>(turno, "FondoInicial") + LeerProp<decimal>(turno, "MontoInicial");
                decimal ventasEf = LeerProp<decimal>(turno, "VentasEfectivo") + LeerProp<decimal>(turno, "TotalEfectivo");
                decimal entradas = LeerProp<decimal>(turno, "EntradasEfectivo") + LeerProp<decimal>(turno, "Entradas");
                decimal salidas = LeerProp<decimal>(turno, "SalidasEfectivo") + LeerProp<decimal>(turno, "Salidas");
                decimal pagosProv = LeerProp<decimal>(turno, "PagosProveedores");

                return Math.Max(0m, fondo + ventasEf + entradas - salidas - pagosProv);
            }
            catch
            {
                return 0m;
            }
        }

        private static string ObtenerTextoCombo(ComboBox cbo, string def) =>
            (cbo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? cbo.SelectedItem?.ToString() ?? def;

        private static bool LeerDecimal(string? txt, out decimal val)
        {
            val = 0m;
            if (string.IsNullOrWhiteSpace(txt)) return false;
            string s = txt.Trim().Replace("$", "").Replace(",", "");
            return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out val) || decimal.TryParse(s, NumberStyles.Any, CultureInfo.CurrentCulture, out val);
        }

        private static T? LeerProp<T>(object obj, string prop)
        {
            var p = obj.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            object? v = p?.GetValue(obj);
            if (v == null) return default;
            try { return (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture); }
            catch { return default; }
        }

        private static DatosBitacoraCuentas CargarBitacora()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RutaBitacora)!);
                return File.Exists(RutaBitacora)
                    ? JsonSerializer.Deserialize<DatosBitacoraCuentas>(File.ReadAllText(RutaBitacora, Encoding.UTF8), OpcionesJson) ?? new()
                    : new();
            }
            catch { return new(); }
        }

        private void GuardarBitacora() => GuardarBitacoraEstatica(_bitacora);

        private static void GuardarBitacoraEstatica(DatosBitacoraCuentas datos)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RutaBitacora)!);
                File.WriteAllText(RutaBitacora, JsonSerializer.Serialize(datos, OpcionesJson), Encoding.UTF8);
            }
            catch { }
        }

        #endregion

        #region ViewModels y Persistencia

        public sealed class ItemProveedorUI
        {
            public Proveedor Entidad { get; }
            public int Id => Entidad.Id;
            public string Empresa => Entidad.Empresa ?? "";
            public string Nombre => Entidad.Nombre ?? "";
            public string Telefono => Entidad.Telefono ?? "";
            public decimal SaldoPendiente => Entidad.SaldoPendiente;
            public bool Activo { get; }
            public int TicketsPendientesCount { get; }
            public List<DayOfWeek> DiasVisita { get; }
            public int PlazoDias { get; }
            public string GiroTexto { get; }

            public bool TieneSaldoPendiente => SaldoPendiente > 0m;
            public string ContactoTexto => string.IsNullOrWhiteSpace(Nombre) ? "Sin contacto" : Nombre;
            public string TelefonoTexto => string.IsNullOrWhiteSpace(Telefono) ? "Sin teléfono" : Telefono;
            public string PlazoCreditoTexto => PlazoDias <= 0 ? "Contado (0 días)" : $"{PlazoDias} días de crédito";
            public string BadgePlazoFondo => PlazoDias > 0 ? "#FDE6C4" : "#DCEBF3";
            public string BadgePlazoTextoColor => PlazoDias > 0 ? "#9C4E00" : "#1D5B79";
            public string ResumenTicketsTexto => TicketsPendientesCount == 0 ? "Sin tickets" : $"{TicketsPendientesCount} {(TicketsPendientesCount == 1 ? "ticket" : "tickets")}";
            public string TextoEstatus => Activo ? "Activo" : "Baja";
            public string ColorEstatus => Activo ? "#166D3B" : "#A32B2B";
            public string FondoEstatus => Activo ? "#DCE6DE" : "#FAD9D9";
            public string TextoBotonAltaBaja => Activo ? "Baja" : "Alta";
            public string BordeTarjetaColor => TieneSaldoPendiente ? "#E5A3A3" : "#CEDCD0";
            public Thickness GrosorBordeTarjeta => TieneSaldoPendiente ? new Thickness(1.5) : new Thickness(1);
            public bool VisitaHoy => DiasVisita.Contains(DateTime.Now.DayOfWeek);
            public string BadgeVisitaFondo => VisitaHoy ? "#1D5B79" : (DiasVisita.Count > 0 ? "#DCEBF3" : "#F1F5F1");
            public string BadgeVisitaTextoColor => VisitaHoy ? "#FFFFFF" : (DiasVisita.Count > 0 ? "#1D5B79" : "#6A8277");
            public string DiasVisitaTexto => DiasVisita.Count == 0 ? "Sin días asignados" : string.Join(", ", DiasVisita.Distinct().OrderBy(d => d == DayOfWeek.Sunday ? 7 : (int)d).Select(d => d switch
            {
                DayOfWeek.Monday => "Lun", DayOfWeek.Tuesday => "Mar", DayOfWeek.Wednesday => "Mié",
                DayOfWeek.Thursday => "Jue", DayOfWeek.Friday => "Vie", DayOfWeek.Saturday => "Sáb", _ => "Dom"
            }));

            public ItemProveedorUI(Proveedor e, bool activo, int ticketsCount, List<DayOfWeek> dias, int plazo, string giro)
            { Entidad = e; Activo = activo; TicketsPendientesCount = ticketsCount; DiasVisita = dias; PlazoDias = plazo; GiroTexto = giro; }
        }

        public sealed class ItemClienteUI
        {
            public Cliente Entidad { get; }
            public int Id => Entidad.Id;
            public string Nombre => Entidad.Nombre ?? "";
            public string Telefono => Entidad.Telefono ?? "";
            public decimal LimiteCredito => Entidad.LimiteCredito;
            public decimal SaldoActual => Entidad.SaldoActual;
            public bool Activo { get; }
            public int TicketsPendientesCount { get; }
            public int MaxDiasAtraso { get; }
            public int DiasPlazoCredito { get; }
            public bool EnLapsoPerdido { get; }

            public bool TieneDeuda => SaldoActual > 0m;
            public string TelefonoTexto => string.IsNullOrWhiteSpace(Telefono) ? "Sin teléfono" : Telefono;
            public string ResumenTicketsPendientesTexto => TicketsPendientesCount == 0 ? "Sin tickets pendientes" : (EnLapsoPerdido ? $"{TicketsPendientesCount} tickets • Lapso perdido ({MaxDiasAtraso} d)" : $"{TicketsPendientesCount} tickets pendientes");
            public string BordeTarjetaColor => EnLapsoPerdido ? "#E07A22" : (TieneDeuda ? "#E5A3A3" : "#CEDCD0");
            public Thickness GrosorBordeTarjeta => (EnLapsoPerdido || TieneDeuda) ? new Thickness(1.5) : new Thickness(1);
            public string TextoEstatus => !Activo ? "Baja" : (EnLapsoPerdido ? "Lapso Perdido" : "Activo");
            public string ColorEstatus => !Activo ? "#A32B2B" : (EnLapsoPerdido ? "#9C4E00" : "#166D3B");
            public string FondoEstatus => !Activo ? "#FAD9D9" : (EnLapsoPerdido ? "#FDE6C4" : "#DCE6DE");
            public string TextoBotonAltaBaja => Activo ? "Baja" : "Alta";

            public ItemClienteUI(Cliente e, bool activo, int ticketsCount, int maxDias, int plazo, bool lapso)
            { Entidad = e; Activo = activo; TicketsPendientesCount = ticketsCount; MaxDiasAtraso = maxDias; DiasPlazoCredito = plazo; EnLapsoPerdido = lapso; }
        }

        public sealed class ItemDeudaEnvaseUI
        {
            public DeudaEnvaseClienteRegistro Registro { get; }
            public string EnvaseNombre => Registro.EnvaseNombre;
            public string ClienteNombre => Registro.ClienteNombre;
            public string Descripcion => Registro.Descripcion;
            public string FolioTicket => Registro.FolioTicket;
            public DateTime Fecha => Registro.Fecha;
            public decimal PrecioDeposito => Registro.PrecioDeposito;
            public decimal PiezasPendientes => Registro.PiezasPendientes;
            public decimal ValorAcumulado => Registro.ValorAcumulado;
            public bool TienePendiente => Registro.TienePendiente;
            public string FechaFolioTexto => $"{FolioTicket} • {Fecha:dd/MM/yyyy}";
            public string CantidadDebidaTexto => TienePendiente ? $"{PiezasPendientes:0.##} pzas pendientes" : "0 pzas (Devuelto)";
            public string BordeTarjetaColor => TienePendiente ? "#E5A3A3" : "#CEDCD0";
            public Thickness GrosorBordeTarjeta => TienePendiente ? new Thickness(1.5) : new Thickness(1);
            public string TextoEstadoBadge => TienePendiente ? "Pendiente" : "Liquidado";
            public string FondoEstadoBadge => TienePendiente ? "#FAD9D9" : "#DCE6DE";
            public string ColorEstadoBadge => TienePendiente ? "#A32B2B" : "#166D3B";

            public ItemDeudaEnvaseUI(DeudaEnvaseClienteRegistro r) => Registro = r;
        }

        public sealed class DatosBitacoraCuentas
        {
            public int SiguienteIdCompraProv { get; set; } = 1;
            public int SiguienteIdVentaCliente { get; set; } = 1;
            public int SiguienteIdDeudaEnvase { get; set; } = 1;
            public int SiguienteIdMovimientoEnvase { get; set; } = 1;

            public HashSet<int> ProveedoresDadosDeBajaIds { get; set; } = new();
            public HashSet<int> ClientesDadosDeBajaIds { get; set; } = new();
            public Dictionary<int, List<DayOfWeek>> DiasVisitaPorProveedorId { get; set; } = new();
            public Dictionary<int, int> PlazoDiasPorProveedorId { get; set; } = new();
            public Dictionary<int, string> GiroPorProveedorId { get; set; } = new();
            public Dictionary<int, int> PlazoDiasPorClienteId { get; set; } = new();

            public List<CompraProveedorTicket> ComprasProveedores { get; set; } = new();
            public List<VentaFiadaClienteTicket> VentasFiadasClientes { get; set; } = new();
            public List<DeudaEnvaseClienteRegistro> DeudasEnvasesClientes { get; set; } = new();
        }

        public sealed class CompraProveedorTicket
        {
            public int Id { get; set; }
            public int ProveedorId { get; set; }
            public string FolioTicket { get; set; } = "";
            public DateTime Fecha { get; set; }
            public string Concepto { get; set; } = "";
            public decimal Total { get; set; }
            public decimal Abonado { get; set; }
            public int DiasPlazo { get; set; }
            public DateTime? FechaVencimiento { get; set; }
            public DateTime? FechaLiquidacion { get; set; }
            [JsonIgnore] public decimal SaldoPendiente => Math.Max(0m, Total - Abonado);
            [JsonIgnore] public bool EsAPlazos => DiasPlazo > 0 || FechaVencimiento.HasValue;
        }

        public sealed class VentaFiadaClienteTicket
        {
            public int Id { get; set; }
            public int ClienteId { get; set; }
            public string FolioTicket { get; set; } = "";
            public DateTime FechaCompra { get; set; }
            public DateTime? FechaPagoFinal { get; set; }
            public string Concepto { get; set; } = "";
            public decimal Total { get; set; }
            public decimal Abonado { get; set; }
            public int DiasPlazo { get; set; }
            [JsonIgnore] public decimal SaldoPendiente => Math.Max(0m, Total - Abonado);
        }

        public sealed class DeudaEnvaseClienteRegistro
        {
            public int Id { get; set; }
            public int ClienteId { get; set; }
            public string ClienteNombre { get; set; } = "";
            public int? CatalogoEnvaseId { get; set; }
            public int ProductoIdBd { get; set; }
            public string EnvaseNombre { get; set; } = "";
            public string Descripcion { get; set; } = "";
            public decimal PrecioDeposito { get; set; }
            public decimal CantidadDebida { get; set; }
            public decimal CantidadDevuelta { get; set; }
            public decimal AbonadoEfectivo { get; set; }
            public string FolioTicket { get; set; } = "";
            public DateTime Fecha { get; set; }
            public bool Activo { get; set; } = true;
            public bool EstaDadoDeBaja { get; set; }
            public List<MovimientoEnvaseRegistro> Movimientos { get; set; } = new();
            [JsonIgnore] public decimal PiezasPendientes => Math.Max(0m, CantidadDebida - CantidadDevuelta);
            [JsonIgnore] public decimal ValorAcumulado => Math.Max(0m, Math.Round((PiezasPendientes * PrecioDeposito) - AbonadoEfectivo, 2));
            [JsonIgnore] public bool TienePendiente => PiezasPendientes > 0m && ValorAcumulado > 0m;
        }

        public sealed class MovimientoEnvaseRegistro
        {
            public int Id { get; set; }
            public DateTime Fecha { get; set; }
            public string TipoMovimiento { get; set; } = "";
            public decimal PiezasAfectadas { get; set; }
            public decimal MontoAfectado { get; set; }
            public string Nota { get; set; } = "";
        }

        #endregion
    }
}