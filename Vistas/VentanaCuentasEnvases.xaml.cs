using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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

        private ItemProveedorUI? _proveedorEnEdicion;
        private ItemProveedorUI? _proveedorPagoActivo;
        private CompraProveedorTicket? _ticketProveedorActivo;

        private ItemClienteUI? _clienteEnEdicion;
        private ItemClienteUI? _clienteAbonoActivo;

        private readonly DatosBitacoraCuentas _bitacora;
        private static readonly string RutaBitacora = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Data", "bitacora_cuentas_envases.json");

        public static event Action? DeudasEnvasesActualizadas;

        public VentanaCuentasEnvases()
        {
            InitializeComponent();
            _bitacora = CargarBitacora();

            Loaded += VentanaCuentasEnvases_Loaded;
            CatalogoEnvasesService.EnvasesActualizados += OnEnvasesActualizados;
            DeudasEnvasesActualizadas += OnEnvasesActualizados;
            SincronizacionPosService.ProveedoresActualizados += OnProveedoresActualizadosGlobal;
            SincronizacionPosService.VentasTurnoActualizadas += OnVentasTurnoActualizadasGlobal;

            Closed += (_, _) =>
            {
                CatalogoEnvasesService.EnvasesActualizados -= OnEnvasesActualizados;
                DeudasEnvasesActualizadas -= OnEnvasesActualizados;
                SincronizacionPosService.ProveedoresActualizados -= OnProveedoresActualizadosGlobal;
                SincronizacionPosService.VentasTurnoActualizadas -= OnVentasTurnoActualizadasGlobal;
            };

            MostrarPestana(1);
        }

        private void VentanaCuentasEnvases_Loaded(object sender, RoutedEventArgs e) => RefrescarTodo();

        private void OnEnvasesActualizados() => Dispatcher.Invoke(CargarDeudasEnvases);
        private void OnProveedoresActualizadosGlobal() => Dispatcher.Invoke(CargarProveedores);
        private void OnVentasTurnoActualizadasGlobal() => Dispatcher.Invoke(CargarClientes);

        // =========================================================================
        // API PÚBLICA PARA CONEXIÓN CON COBRO PRINCIPAL (PRODUCTO CON ENVASE SIN VACÍO)
        // =========================================================================
        public static void RegistrarDeudaEnvaseCliente(
            int clienteId,
            string clienteNombre,
            int? catalogoEnvaseId,
            int productoIdBd,
            string envaseNombre,
            string descripcion,
            decimal precioDeposito,
            decimal cantidadDebida,
            string? folioTicket = null)
        {
            if (cantidadDebida <= 0m) return;

            var bitacora = CargarBitacora();
            bitacora.DeudasEnvasesClientes.Add(new DeudaEnvaseClienteRegistro
            {
                Id = bitacora.SiguienteIdDeudaEnvase++,
                ClienteId = clienteId,
                ClienteNombre = string.IsNullOrWhiteSpace(clienteNombre) ? "Cliente" : clienteNombre.Trim(),
                CatalogoEnvaseId = catalogoEnvaseId,
                ProductoIdBd = productoIdBd,
                EnvaseNombre = string.IsNullOrWhiteSpace(envaseNombre) ? "Envase retornable" : envaseNombre.Trim(),
                Descripcion = string.IsNullOrWhiteSpace(descripcion) ? "Retornable pendiente de entrega" : descripcion.Trim(),
                PrecioDeposito = precioDeposito,
                CantidadDebida = cantidadDebida,
                FolioTicket = string.IsNullOrWhiteSpace(folioTicket) ? $"VTA-{DateTime.Now:HHmmss}" : folioTicket,
                Fecha = DateTime.Now
            });

            GuardarBitacoraEstatica(bitacora);
            DeudasEnvasesActualizadas?.Invoke();
        }

        // =========================================================================
        // NAVEGACIÓN ENTRE PESTAÑAS
        // =========================================================================
        private void BtnTabProveedores_Click(object sender, RoutedEventArgs e) => MostrarPestana(1);
        private void BtnTabClientes_Click(object sender, RoutedEventArgs e) => MostrarPestana(2);
        private void BtnTabEnvases_Click(object sender, RoutedEventArgs e) => MostrarPestana(3);

        private void MostrarPestana(int numero)
        {
            PanelPestanaProveedores.Visibility = numero == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelPestanaClientes.Visibility = numero == 2 ? Visibility.Visible : Visibility.Collapsed;
            PanelPestanaEnvases.Visibility = numero == 3 ? Visibility.Visible : Visibility.Collapsed;

            var activo = (Style)FindResource("BotonTabActivo");
            var inactivo = (Style)FindResource("BotonTabInactivo");

            BtnTabProveedores.Style = numero == 1 ? activo : inactivo;
            BtnTabClientes.Style = numero == 2 ? activo : inactivo;
            BtnTabEnvases.Style = numero == 3 ? activo : inactivo;
        }

        private void RefrescarTodo()
        {
            CargarProveedores();
            CargarClientes();
            CargarDeudasEnvases();
        }

        // =========================================================================
        // MODAL DE SEGURIDAD: VALIDACIÓN DE CREDENCIALES DE ADMINISTRADOR
        // =========================================================================
        private bool SolicitarAutorizacionAdministrador(string accionDescripcion)
        {
            var dlg = new Window
            {
                Title = "Autorización de Administrador",
                Width = 410,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Owner = this,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCE6DE")),
                FontFamily = FontFamily
            };

            var card = new Border
            {
                Margin = new Thickness(16),
                Padding = new Thickness(20),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F7FAF7")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Permiso de Administrador Requerido",
                FontSize = 16.5,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"))
            });
            stack.Children.Add(new TextBlock
            {
                Text = accionDescripcion,
                FontSize = 12.5,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B6659")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 14)
            });

            stack.Children.Add(new TextBlock { Text = "Usuario Administrador *:", Style = (Style)FindResource("EtiquetaCampo") });
            var txtUser = new TextBox { Style = (Style)FindResource("CampoTexto"), Tag = "Ej. admin", Margin = new Thickness(0, 0, 0, 10) };
            stack.Children.Add(txtUser);

            stack.Children.Add(new TextBlock { Text = "Contraseña *:", Style = (Style)FindResource("EtiquetaCampo") });
            var borderPass = new Border
            {
                Height = 35,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#AEC6B2")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 0, 8, 0)
            };
            var txtPass = new PasswordBox { BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13.5 };
            borderPass.Child = txtPass;
            stack.Children.Add(borderPass);

            var txtError = new TextBlock
            {
                Visibility = Visibility.Collapsed,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A32B2B")),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };
            stack.Children.Add(txtError);

            var botones = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };

            var btnCancelar = new Button { Content = "Cancelar", Style = (Style)FindResource("BotonSecundario"), Margin = new Thickness(0, 0, 8, 0) };
            var btnAutorizar = new Button { Content = "Autorizar", Style = (Style)FindResource("BotonVerde") };

            bool autorizado = false;

            void Validar()
            {
                string u = txtUser.Text.Trim();
                string p = txtPass.Password;
                if (string.IsNullOrWhiteSpace(u) || string.IsNullOrWhiteSpace(p))
                {
                    txtError.Text = "Ingresa usuario y contraseña de administrador.";
                    txtError.Visibility = Visibility.Visible;
                    return;
                }

                var res = _repoUsuarios.ValidarLogin(u, p);
                if (!res.Exitoso || res.Usuario == null)
                {
                    txtError.Text = res.Mensaje;
                    txtError.Visibility = Visibility.Visible;
                    txtPass.Clear();
                    txtPass.Focus();
                    return;
                }

                if (!EsUsuarioAdministrador(res.Usuario))
                {
                    txtError.Text = "El usuario ingresado no tiene privilegios de Administrador.";
                    txtError.Visibility = Visibility.Visible;
                    txtPass.Clear();
                    txtUser.Focus();
                    return;
                }

                autorizado = true;
                dlg.DialogResult = true;
                dlg.Close();
            }

            btnCancelar.Click += (_, _) => dlg.Close();
            btnAutorizar.Click += (_, _) => Validar();
            txtUser.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; txtPass.Focus(); } };
            txtPass.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Validar(); } };

            botones.Children.Add(btnCancelar);
            botones.Children.Add(btnAutorizar);
            stack.Children.Add(botones);

            card.Child = stack;
            dlg.Content = card;
            dlg.Loaded += (_, _) => txtUser.Focus();
            dlg.ShowDialog();

            return autorizado;
        }

        private static bool EsUsuarioAdministrador(Usuario u)
        {
            if (u.NombreUsuario.Equals("admin", StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var propName in new[] { "Rol", "TipoUsuario", "Perfil", "Nivel" })
            {
                string? val = LeerPropiedad<string>(u, propName);
                if (!string.IsNullOrWhiteSpace(val) && val.Contains("Admin", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            bool? esAdmin = LeerPropiedad<bool?>(u, "EsAdministrador");
            return esAdmin == true;
        }

        // =========================================================================
        // 1. PESTAÑA PROVEEDORES (SALDO DINÁMICO POR TICKETS + ALTA/BAJA + PAGO POR TICKET)
        // =========================================================================
        private void CargarProveedores()
        {
            var lista = _repo.ObtenerProveedores(incluirInactivos: true);
            bool bitacoraModificada = false;

            foreach (var p in lista)
            {
                var ticketsProv = _bitacora.ComprasProveedores.Where(t => t.ProveedorId == p.Id).ToList();

                // Migración automática si el proveedor traía saldo previo en BD sin tickets registrados aún
                if (ticketsProv.Count == 0 && p.SaldoPendiente > 0m)
                {
                    var ticketMigrado = new CompraProveedorTicket
                    {
                        Id = _bitacora.SiguienteIdCompraProv++,
                        ProveedorId = p.Id,
                        FolioTicket = $"COMP-{p.Id:D3}-01",
                        Fecha = DateTime.Now,
                        Concepto = "Compra pendiente registrada",
                        Total = p.SaldoPendiente,
                        Abonado = 0m
                    };
                    _bitacora.ComprasProveedores.Add(ticketMigrado);
                    ticketsProv.Add(ticketMigrado);
                    bitacoraModificada = true;
                }

                // El saldo pendiente se calcula dinámicamente únicamente desde tickets pendientes
                decimal saldoDinamico = ticketsProv.Sum(t => t.SaldoPendiente);
                if (p.SaldoPendiente != saldoDinamico)
                {
                    var resSaldo = _repo.EstablecerSaldoPendienteProveedor(p.Id, saldoDinamico);
                    if (!resSaldo.Exitoso)
                        MessageBox.Show(resSaldo.Mensaje, "Sincronización de saldo", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                p.SaldoPendiente = saldoDinamico;
            }

            if (bitacoraModificada)
                GuardarBitacora();

            _proveedores = lista.Select(p =>
            {
                bool dadoDeBaja = !p.Activo || _bitacora.ProveedoresDadosDeBajaIds.Contains(p.Id);
                int pendientes = _bitacora.ComprasProveedores.Count(t => t.ProveedorId == p.Id && t.SaldoPendiente > 0m);
                return new ItemProveedorUI(p, !dadoDeBaja, pendientes);
            }).ToList();

            AplicarFiltroProveedores();
        }

        private void AplicarFiltroProveedores()
        {
            if (!IsLoaded || ListaProveedoresControl == null) return;

            string q = (TxtBuscarProveedor?.Text ?? string.Empty).Trim().ToLowerInvariant();
            string estadoFiltro = ObtenerTextoCombo(CboEstadoProv, "Activos");
            bool soloConSaldo = ChkSoloProvConSaldo?.IsChecked == true;

            var filtrados = _proveedores.Where(p =>
            {
                bool estadoOk = estadoFiltro switch
                {
                    "Activos" => p.Activo,
                    "Dados de baja" => !p.Activo,
                    _ => true
                };

                bool textoOk = string.IsNullOrEmpty(q)
                    || (p.Empresa?.ToLowerInvariant().Contains(q) ?? false)
                    || (p.Nombre?.ToLowerInvariant().Contains(q) ?? false)
                    || (p.Telefono?.ToLowerInvariant().Contains(q) ?? false);

                bool saldoOk = !soloConSaldo || p.SaldoPendiente > 0m;
                return estadoOk && textoOk && saldoOk;
            }).ToList();

            ListaProveedoresControl.ItemsSource = filtrados;
            TxtSinProveedores.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            decimal totalPorPagar = filtrados.Sum(p => p.SaldoPendiente);
            TxtResumenProveedores.Text = $"{filtrados.Count} proveedores • Por pagar: {totalPorPagar:C2}";
        }

        private void TxtBuscarProveedor_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltroProveedores();
        private void FiltroProveedores_Changed(object sender, RoutedEventArgs e) => AplicarFiltroProveedores();
        private void FiltroProveedores_SelectionChanged(object sender, SelectionChangedEventArgs e) => AplicarFiltroProveedores();

        private void BtnGuardarProveedor_Click(object sender, RoutedEventArgs e)
        {
            string empresa = TxtProvEmpresa.Text.Trim();
            if (string.IsNullOrWhiteSpace(empresa))
            {
                MessageBox.Show("El campo Empresa / Marca es obligatorio.", "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtProvEmpresa.Focus();
                return;
            }

            string contacto = TxtProvNombre.Text.Trim();
            string tel = TxtProvTel.Text.Trim();

            if (_proveedorEnEdicion == null)
            {
                // Se crea siempre con saldo $0.00; el saldo crece dinámicamente al registrar tickets en "Compras"
                var res = _repo.CrearProveedor(empresa, contacto, tel, 0m);
                MessageBox.Show(res.Mensaje, "Proveedores", MessageBoxButton.OK, res.Exitoso ? MessageBoxImage.Information : MessageBoxImage.Warning);
                if (res.Exitoso)
                {
                    LimpiarFormularioProveedor();
                    CargarProveedores();
                }
            }
            else
            {
                _proveedorEnEdicion.Entidad.Empresa = empresa;
                _proveedorEnEdicion.Entidad.Nombre = contacto;
                _proveedorEnEdicion.Entidad.Telefono = tel;
                var res = _repo.ActualizarProveedor(_proveedorEnEdicion.Entidad);
                if (!res.Exitoso)
                {
                    MessageBox.Show(res.Mensaje, "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning);
                    CargarProveedores();
                    return;
                }

                MessageBox.Show($"Datos actualizados para '{empresa}'.", "Proveedores", MessageBoxButton.OK, MessageBoxImage.Information);
                LimpiarFormularioProveedor();
                CargarProveedores();
            }
        }

        private void BtnEditarProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemProveedorUI prov }) return;

            if (!SolicitarAutorizacionAdministrador($"Autoriza la edición de datos del proveedor '{prov.Empresa}'."))
                return;

            _proveedorEnEdicion = prov;
            TxtTituloFormProv.Text = $"Editar Proveedor: {prov.Empresa}";
            BtnGuardarProveedor.Content = "Guardar Cambios";

            TxtProvEmpresa.Text = prov.Empresa;
            TxtProvNombre.Text = prov.Nombre;
            TxtProvTel.Text = prov.Telefono;
            TxtProvEmpresa.Focus();
        }

        private void BtnToggleBajaProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemProveedorUI prov }) return;

            if (!SolicitarAutorizacionAdministrador($"Autoriza cambiar el estado del proveedor '{prov.Empresa}'."))
                return;

            if (prov.Activo)
            {
                if (prov.SaldoPendiente > 0m)
                {
                    var rSaldo = MessageBox.Show(
                        $"El proveedor '{prov.Empresa}' aún tiene un saldo pendiente de {prov.SaldoPendiente:C2}.\n¿Deseas darlo de baja de todos modos?",
                        "Proveedor con saldo pendiente", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (rSaldo != MessageBoxResult.Yes) return;
                }
                else
                {
                    var rConf = MessageBox.Show($"¿Dar de baja al proveedor '{prov.Empresa}'?\nPodrás consultarlo y reactivarlo desde el filtro 'Dados de baja'.",
                        "Baja de Proveedor", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (rConf != MessageBoxResult.Yes) return;
                }
            }

            bool nuevoEstado = !prov.Activo;
            var resultadoEstado = _repo.CambiarEstadoProveedor(prov.Id, nuevoEstado);
            if (!resultadoEstado.Exitoso)
            {
                MessageBox.Show(resultadoEstado.Mensaje, "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (nuevoEstado)
                _bitacora.ProveedoresDadosDeBajaIds.Remove(prov.Id);
            else
                _bitacora.ProveedoresDadosDeBajaIds.Add(prov.Id);

            if (nuevoEstado)
                MessageBox.Show($"Proveedor '{prov.Empresa}' reactivado (Alta).", "Alta de Proveedor", MessageBoxButton.OK, MessageBoxImage.Information);

            GuardarBitacora();
            CargarProveedores();
        }

        private void BtnLimpiarProveedor_Click(object sender, RoutedEventArgs e) => LimpiarFormularioProveedor();

        private void LimpiarFormularioProveedor()
        {
            _proveedorEnEdicion = null;
            TxtTituloFormProv.Text = "Alta de Proveedor";
            BtnGuardarProveedor.Content = "Agregar Proveedor";
            TxtProvEmpresa.Clear();
            TxtProvNombre.Clear();
            TxtProvTel.Clear();
        }

        // =========================================================================
        // MODAL "COMPRAS" DE PROVEEDOR Y PAGO POR TICKET ESPECÍFICO
        // =========================================================================
        private void BtnComprasProveedorFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemProveedorUI prov }) return;

            var dlg = new Window
            {
                Title = $"Compras y Tickets - {prov.Empresa}",
                Width = 920,
                Height = 580,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCE6DE")),
                FontFamily = FontFamily
            };

            var card = new Border
            {
                Margin = new Thickness(14),
                Padding = new Thickness(16),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F1")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Encabezado
            var header = new DockPanel { LastChildFill = false };
            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = $"Compras Registradas — {prov.Empresa}",
                FontSize = 18,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"))
            });
            info.Children.Add(new TextBlock
            {
                Text = "Registra tickets de compra a crédito o selecciona un ticket pendiente para abonarlo/liquidarlo.",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B6659"))
            });
            DockPanel.SetDock(info, Dock.Left);
            header.Children.Add(info);

            var txtSaldoHeader = new TextBlock
            {
                Text = $"Saldo Pendiente Total: {prov.SaldoPendiente:C2}",
                FontSize = 14.5,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9C4E00")),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(txtSaldoHeader, Dock.Right);
            header.Children.Add(txtSaldoHeader);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            // Barra de registro rápido de compra (ticket)
            var boxNuevaCompra = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6EFE8")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12)
            };
            var gridCompra = new Grid();
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            gridCompra.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txtFolioCompra = new TextBox { Style = (Style)FindResource("CampoTexto"), Tag = "Folio / Nota #", Text = $"FAC-{_bitacora.SiguienteIdCompraProv:D4}" };
            var txtConceptoCompra = new TextBox { Style = (Style)FindResource("CampoTexto"), Tag = "Descripción / Mercancía surtida..." };
            var txtTotalCompra = new TextBox { Style = (Style)FindResource("CampoTexto"), Tag = "Total ($)" };
            var btnAgregarCompra = new Button { Content = "+ Registrar Compra", Style = (Style)FindResource("BotonVerde") };
            btnAgregarCompra.IsEnabled = prov.Activo;
            if (!prov.Activo)
                btnAgregarCompra.ToolTip = "Los proveedores dados de baja conservan su historial y pueden recibir pagos, pero no nuevas compras.";

            Grid.SetColumn(txtFolioCompra, 0);
            Grid.SetColumn(txtConceptoCompra, 2);
            Grid.SetColumn(txtTotalCompra, 4);
            Grid.SetColumn(btnAgregarCompra, 6);
            gridCompra.Children.Add(txtFolioCompra);
            gridCompra.Children.Add(txtConceptoCompra);
            gridCompra.Children.Add(txtTotalCompra);
            gridCompra.Children.Add(btnAgregarCompra);
            boxNuevaCompra.Child = gridCompra;
            Grid.SetRow(boxNuevaCompra, 2);
            grid.Children.Add(boxNuevaCompra);

            // Lista de tickets de compra
            var listaTickets = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            void RefrescarTicketsModal()
            {
                var tickets = _bitacora.ComprasProveedores
                    .Where(t => t.ProveedorId == prov.Id)
                    .OrderByDescending(t => t.SaldoPendiente > 0m)
                    .ThenByDescending(t => t.Fecha)
                    .ToList();

                listaTickets.Items.Clear();
                foreach (var t in tickets)
                {
                    bool pendiente = t.SaldoPendiente > 0m;
                    var rowCard = new Border
                    {
                        Background = Brushes.White,
                        BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pendiente ? "#E5B978" : "#C4D6C8")),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(12, 9, 12, 9),
                        Margin = new Thickness(0, 0, 0, 6)
                    };

                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    rowGrid.Children.Add(ColTexto(t.FolioTicket, 0, true, "#143628"));
                    rowGrid.Children.Add(ColTexto(t.Fecha.ToString("dd/MM/yyyy HH:mm"), 1, false, "#4B6659"));
                    rowGrid.Children.Add(ColTexto(t.Concepto, 2, false, "#143628"));
                    rowGrid.Children.Add(ColTexto($"Total: {t.Total:C2}", 3, false, "#4B6659"));
                    rowGrid.Children.Add(ColTexto(pendiente ? $"Pendiente: {t.SaldoPendiente:C2}" : "Pagado", 4, true, pendiente ? "#A32B2B" : "#166D3B"));

                    if (pendiente)
                    {
                        var btnPagarTicket = new Button
                        {
                            Content = "Seleccionar para Pagar",
                            Style = (Style)FindResource("BotonFilaVerde")
                        };
                        var ticketCapturado = t;
                        btnPagarTicket.Click += (_, _) =>
                        {
                            AbrirPanelAbonoParaTicketProveedor(prov, ticketCapturado);
                            dlg.Close();
                        };
                        Grid.SetColumn(btnPagarTicket, 5);
                        rowGrid.Children.Add(btnPagarTicket);
                    }

                    rowCard.Child = rowGrid;
                    listaTickets.Items.Add(rowCard);
                }

                decimal nuevoTotalProv = tickets.Sum(x => x.SaldoPendiente);
                txtSaldoHeader.Text = $"Saldo Pendiente Total: {nuevoTotalProv:C2}";
            }

            btnAgregarCompra.Click += (_, _) =>
            {
                string folio = txtFolioCompra.Text.Trim();
                string concepto = txtConceptoCompra.Text.Trim();
                if (string.IsNullOrWhiteSpace(folio)) folio = $"FAC-{_bitacora.SiguienteIdCompraProv:D4}";
                if (string.IsNullOrWhiteSpace(concepto)) concepto = "Compra de mercancía a crédito";

                if (!LeerDecimal(txtTotalCompra.Text, out decimal totalCompra) || totalCompra <= 0m)
                {
                    MessageBox.Show("Ingresa un monto válido mayor a $0.00 para la compra.", "Compras", MessageBoxButton.OK, MessageBoxImage.Warning);
                    txtTotalCompra.Focus();
                    return;
                }

                var nuevaCompra = new CompraProveedorTicket
                {
                    Id = _bitacora.SiguienteIdCompraProv++,
                    ProveedorId = prov.Id,
                    FolioTicket = folio,
                    Fecha = DateTime.Now,
                    Concepto = concepto,
                    Total = totalCompra,
                    Abonado = 0m
                };

                var resSaldo = _repo.AumentarSaldoPendienteProveedor(prov.Id, totalCompra);
                if (!resSaldo.Exitoso)
                {
                    MessageBox.Show(resSaldo.Mensaje, "Compras", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _bitacora.ComprasProveedores.Add(nuevaCompra);
                decimal saldoActualizado = _bitacora.ComprasProveedores.Where(x => x.ProveedorId == prov.Id).Sum(x => x.SaldoPendiente);
                RegistrarBitacoraProveedor(prov.Id, folio, $"Compra registrada: {concepto}", totalCompra, 0m, saldoActualizado);

                txtTotalCompra.Clear();
                txtConceptoCompra.Clear();
                txtFolioCompra.Text = $"FAC-{_bitacora.SiguienteIdCompraProv:D4}";

                RefrescarTicketsModal();
                CargarProveedores();
            };

            RefrescarTicketsModal();
            Grid.SetRow(listaTickets, 4);
            grid.Children.Add(listaTickets);

            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario"), HorizontalAlignment = HorizontalAlignment.Right };
            btnCerrar.Click += (_, _) => dlg.Close();
            Grid.SetRow(btnCerrar, 6);
            grid.Children.Add(btnCerrar);

            card.Child = grid;
            dlg.Content = card;
            dlg.ShowDialog();
        }

        private static TextBlock ColTexto(string texto, int col, bool bold, string hexColor)
        {
            var tb = new TextBlock
            {
                Text = texto,
                FontSize = 12.5,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hexColor)),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(tb, col);
            return tb;
        }

        private void AbrirPanelAbonoParaTicketProveedor(ItemProveedorUI prov, CompraProveedorTicket ticket)
        {
            _proveedorPagoActivo = prov;
            _ticketProveedorActivo = ticket;

            TxtProvSeleccionadoNombre.Text = prov.Empresa;
            TxtTicketProvSeleccionado.Text = $"Ticket: {ticket.FolioTicket}  •  Saldo: {ticket.SaldoPendiente:C2}";
            TxtAbonoProv.Text = ticket.SaldoPendiente.ToString("0.00", CultureInfo.InvariantCulture);
            TxtNotaAbonoProv.Clear();
            CboMetodoAbonoProv.SelectedIndex = 0;

            ActualizarInfoMetodoPagoProveedor();
            PanelAbonoProveedor.Visibility = Visibility.Visible;
            TxtAbonoProv.Focus();
            TxtAbonoProv.SelectAll();
        }

        private void BtnCerrarPanelAbonoProv_Click(object sender, RoutedEventArgs e)
        {
            _proveedorPagoActivo = null;
            _ticketProveedorActivo = null;
            PanelAbonoProveedor.Visibility = Visibility.Collapsed;
        }

        private void CboMetodoAbonoProv_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            ActualizarInfoMetodoPagoProveedor();

        private void ActualizarInfoMetodoPagoProveedor()
        {
            if (TxtImpactoCajaProv == null || LblNotaAbonoProv == null) return;

            string metodo = ObtenerTextoCombo(CboMetodoAbonoProv, "Efectivo de caja");
            if (metodo == "Efectivo de caja")
            {
                decimal disponibleCaja = ObtenerEfectivoDisponibleEnCaja();
                TxtImpactoCajaProv.Text = $"Efectivo disponible en caja: {disponibleCaja:C2}";
                LblNotaAbonoProv.Text = "Nota / Referencia (opcional):";
                TxtNotaAbonoProv.Tag = "Ej. Recibo firmado en mostrador...";
            }
            else if (metodo == "Dinero externo")
            {
                TxtImpactoCajaProv.Text = "No descuenta de caja • Requiere justificación obligatoria";
                LblNotaAbonoProv.Text = "Descripción / Origen del dinero externo * (OBLIGATORIO):";
                TxtNotaAbonoProv.Tag = "Explica de dónde salió el dinero (ej. caja chica dueño, efectivo personal)...";
            }
            else
            {
                TxtImpactoCajaProv.Text = "Transferencia bancaria • Sin impacto en efectivo de caja";
                LblNotaAbonoProv.Text = "Referencia / Clave de rastreo (opcional):";
                TxtNotaAbonoProv.Tag = "Ej. SPEI-90412 o cuenta destino...";
            }
        }

        private void BtnAbonoProveedor_Click(object sender, RoutedEventArgs e)
        {
            if (_proveedorPagoActivo == null || _ticketProveedorActivo == null)
            {
                MessageBox.Show("Haz clic en 'Compras' de un proveedor y selecciona un ticket pendiente.", "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!LeerDecimal(TxtAbonoProv.Text, out decimal monto) || monto <= 0m)
            {
                MessageBox.Show("Ingresa un monto válido mayor a $0.00.", "Proveedores", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtAbonoProv.Focus();
                return;
            }

            if (monto > _ticketProveedorActivo.SaldoPendiente)
            {
                MessageBox.Show($"El monto ({monto:C2}) no puede exceder el saldo pendiente del ticket {_ticketProveedorActivo.FolioTicket} ({_ticketProveedorActivo.SaldoPendiente:C2}).",
                    "Monto excedido", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtAbonoProv.Focus();
                TxtAbonoProv.SelectAll();
                return;
            }

            string metodo = ObtenerTextoCombo(CboMetodoAbonoProv, "Efectivo de caja");
            string nota = TxtNotaAbonoProv.Text.Trim();

            // Validación 1: Efectivo de caja vs fondos disponibles
            if (metodo == "Efectivo de caja")
            {
                decimal efectivoEnCaja = ObtenerEfectivoDisponibleEnCaja();
                if (monto > efectivoEnCaja)
                {
                    MessageBox.Show(
                        $"Fondos insuficientes en caja.\n\n" +
                        $"Efectivo disponible actualmente en caja: {efectivoEnCaja:C2}\n" +
                        $"Monto que intentas pagar: {monto:C2}\n\n" +
                        $"Reduce el monto o selecciona 'Dinero externo' / 'Transferencia'.",
                        "Insuficiencia de efectivo en caja", MessageBoxButton.OK, MessageBoxImage.Warning);
                    TxtAbonoProv.Focus();
                    TxtAbonoProv.SelectAll();
                    return;
                }
            }
            // Validación 2: Dinero externo exige nota/descripción obligatoria
            else if (metodo == "Dinero externo" && string.IsNullOrWhiteSpace(nota))
            {
                MessageBox.Show("Para pagos con 'Dinero externo' es obligatorio describir cómo o de dónde salió el dinero.",
                    "Descripción obligatoria", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtNotaAbonoProv.Focus();
                return;
            }

            string folioPago = $"PAG-{_bitacora.SiguienteFolioPago:D4}";
            var confirm = MessageBox.Show(
                $"¿Confirmar pago al ticket {_ticketProveedorActivo.FolioTicket}?\n\n" +
                $"Proveedor: {_proveedorPagoActivo.Empresa}\n" +
                $"Monto: {monto:C2}\n" +
                $"Método: {metodo}" +
                (metodo == "Efectivo de caja" ? "\n\nEste importe se descontará del efectivo en caja." : ""),
                "Confirmar Pago de Ticket", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            string metodoRepo = metodo == "Efectivo de caja" ? "Efectivo" : metodo;
            var resultadoPago = _repo.RegistrarAbonoProveedor(_proveedorPagoActivo.Id, monto, metodoRepo, usuarioId);
            if (!resultadoPago.Exitoso)
            {
                MessageBox.Show(resultadoPago.Mensaje, "Error al registrar el pago", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (metodo == "Efectivo de caja")
                RegistrarSalidaEfectivoCaja(monto, $"Pago ticket {_ticketProveedorActivo.FolioTicket} - {_proveedorPagoActivo.Empresa}", usuarioId);

            SincronizacionPosService.RegistrarPagoProveedorReporte(
                folioPago,
                _proveedorPagoActivo.Empresa,
                _ticketProveedorActivo.FolioTicket,
                monto,
                metodo,
                nota);

            _ticketProveedorActivo.Abonado += monto;
            _bitacora.SiguienteFolioPago++;

            decimal nuevoSaldoProv = _bitacora.ComprasProveedores
                .Where(t => t.ProveedorId == _proveedorPagoActivo.Id)
                .Sum(t => t.SaldoPendiente);

            string conceptoBitacora = string.IsNullOrWhiteSpace(nota)
                ? $"Pago ticket {_ticketProveedorActivo.FolioTicket} ({metodo})"
                : $"Pago ticket {_ticketProveedorActivo.FolioTicket} ({metodo}) - {nota}";

            RegistrarBitacoraProveedor(_proveedorPagoActivo.Id, folioPago, conceptoBitacora, 0m, monto, nuevoSaldoProv);

            MessageBox.Show($"Pago registrado correctamente.\nFolio: {folioPago}\nSaldo restante del ticket: {_ticketProveedorActivo.SaldoPendiente:C2}",
                "Pago aplicado", MessageBoxButton.OK, MessageBoxImage.Information);

            BtnCerrarPanelAbonoProv_Click(sender, e);
            CargarProveedores();
        }

        // =========================================================================
        // 2. PESTAÑA CLIENTES (FIADO: ALTA/BAJA, ADMIN AL EDITAR, ABONO POR TICKET)
        // =========================================================================
        private void CargarClientes()
        {
            var lista = _repo.ObtenerClientes(incluirInactivos: true);
            SincronizarTicketsFiadosClientes(lista);

            _clientes = lista.Select(c =>
            {
                bool dadoDeBaja = !c.Activo || _bitacora.ClientesDadosDeBajaIds.Contains(c.Id);
                int ticketsPend = _bitacora.TicketsFiadosClientes.Count(t => t.ClienteId == c.Id && t.SaldoPendiente > 0m);
                return new ItemClienteUI(c, !dadoDeBaja, ticketsPend);
            }).ToList();

            AplicarFiltroClientes();
        }

        private void SincronizarTicketsFiadosClientes(List<Cliente> clientesBd)
        {
            bool cambio = false;

            // Convierte cargos históricos de la bitácora que aún no tengan registro en TicketsFiadosClientes
            foreach (var mov in _bitacora.MovimientosClientes.Where(m => m.Cargo > 0m))
            {
                bool existe = _bitacora.TicketsFiadosClientes.Any(t =>
                    t.ClienteId == mov.ClienteId &&
                    string.Equals(t.Folio, mov.Folio, StringComparison.OrdinalIgnoreCase));

                if (!existe)
                {
                    _bitacora.TicketsFiadosClientes.Add(new TicketFiadoCliente
                    {
                        Id = _bitacora.SiguienteIdTicketCliente++,
                        ClienteId = mov.ClienteId,
                        Folio = string.IsNullOrWhiteSpace(mov.Folio) ? $"FIA-{_bitacora.SiguienteIdTicketCliente:D4}" : mov.Folio,
                        Fecha = mov.Fecha,
                        Concepto = mov.Concepto,
                        Total = mov.Cargo,
                        Abonado = 0m
                    });
                    cambio = true;
                }
            }

            // Si un cliente tiene deuda en BD pero ningún ticket pendiente en bitácora, crea ticket respaldo
            foreach (var cli in clientesBd)
            {
                var ticketsCli = _bitacora.TicketsFiadosClientes.Where(t => t.ClienteId == cli.Id).ToList();
                decimal sumaPendienteTickets = ticketsCli.Sum(t => t.SaldoPendiente);

                if (cli.SaldoActual > 0m && sumaPendienteTickets == 0m)
                {
                    _bitacora.TicketsFiadosClientes.Add(new TicketFiadoCliente
                    {
                        Id = _bitacora.SiguienteIdTicketCliente++,
                        ClienteId = cli.Id,
                        Folio = $"FIA-{cli.Id:D3}-01",
                        Fecha = DateTime.Now,
                        Concepto = "Saldo fiado pendiente",
                        Total = cli.SaldoActual,
                        Abonado = 0m
                    });
                    cambio = true;
                }
            }

            if (cambio)
                GuardarBitacora();
        }

        private void AplicarFiltroClientes()
        {
            if (!IsLoaded || ListaClientesControl == null) return;

            string q = (TxtBuscarCliente?.Text ?? string.Empty).Trim().ToLowerInvariant();
            string estadoFiltro = ObtenerTextoCombo(CboEstadoClientes, "Activos");
            bool soloConDeuda = ChkSoloClientesDeuda?.IsChecked == true;

            var filtrados = _clientes.Where(c =>
            {
                bool estadoOk = estadoFiltro switch
                {
                    "Activos" => c.Activo,
                    "Dados de baja" => !c.Activo,
                    _ => true
                };

                bool textoOk = string.IsNullOrEmpty(q)
                    || (c.Nombre?.ToLowerInvariant().Contains(q) ?? false)
                    || (c.Telefono?.ToLowerInvariant().Contains(q) ?? false);

                bool deudaOk = !soloConDeuda || c.SaldoActual > 0m;
                return estadoOk && textoOk && deudaOk;
            }).ToList();

            ListaClientesControl.ItemsSource = filtrados;
            TxtSinClientes.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            decimal carteraTotal = filtrados.Sum(c => c.SaldoActual);
            TxtResumenClientes.Text = $"{filtrados.Count} clientes • Cartera total: {carteraTotal:C2}";
        }

        private void TxtBuscarCliente_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltroClientes();
        private void FiltroClientes_Changed(object sender, RoutedEventArgs e) => AplicarFiltroClientes();
        private void FiltroClientes_SelectionChanged(object sender, SelectionChangedEventArgs e) => AplicarFiltroClientes();

        private void BtnGuardarCliente_Click(object sender, RoutedEventArgs e)
        {
            string nombre = TxtCliNombre.Text.Trim();
            if (string.IsNullOrWhiteSpace(nombre))
            {
                MessageBox.Show("El nombre completo del cliente es obligatorio.", "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCliNombre.Focus();
                return;
            }

            if (!LeerDecimal(TxtCliLimite.Text, out decimal limite) || limite < 0m)
            {
                MessageBox.Show("Ingresa un límite de crédito válido.", "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtCliLimite.Focus();
                return;
            }

            string tel = TxtCliTel.Text.Trim();

            if (_clienteEnEdicion == null)
            {
                var res = _repo.CrearCliente(nombre, tel, limite);
                MessageBox.Show(res.Mensaje, "Clientes", MessageBoxButton.OK, res.Exitoso ? MessageBoxImage.Information : MessageBoxImage.Warning);
                if (res.Exitoso)
                {
                    LimpiarFormularioCliente();
                    CargarClientes();
                }
            }
            else
            {
                _clienteEnEdicion.Entidad.Nombre = nombre;
                _clienteEnEdicion.Entidad.Telefono = tel;
                _clienteEnEdicion.Entidad.LimiteCredito = limite;
                var res = _repo.ActualizarCliente(_clienteEnEdicion.Entidad);
                if (!res.Exitoso)
                {
                    MessageBox.Show(res.Mensaje, "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning);
                    CargarClientes();
                    return;
                }

                MessageBox.Show($"Datos actualizados para '{nombre}'.", "Clientes", MessageBoxButton.OK, MessageBoxImage.Information);
                LimpiarFormularioCliente();
                CargarClientes();
            }
        }

        private void BtnEditarClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;

            if (!SolicitarAutorizacionAdministrador($"Autoriza la edición de datos o límite de crédito de '{cli.Nombre}'."))
                return;

            _clienteEnEdicion = cli;
            TxtTituloFormCliente.Text = $"Editar Cliente: {cli.Nombre}";
            BtnGuardarCliente.Content = "Guardar Cambios";

            TxtCliNombre.Text = cli.Nombre;
            TxtCliTel.Text = cli.Telefono;
            TxtCliLimite.Text = cli.LimiteCredito.ToString("0.00", CultureInfo.InvariantCulture);
            TxtCliNombre.Focus();
        }

        private void BtnToggleBajaClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;

            if (!SolicitarAutorizacionAdministrador($"Autoriza cambiar el estado del cliente '{cli.Nombre}'."))
                return;

            if (cli.Activo)
            {
                if (cli.SaldoActual > 0m)
                {
                    var rDeuda = MessageBox.Show(
                        $"El cliente '{cli.Nombre}' tiene un adeudo vigente de {cli.SaldoActual:C2}.\n¿Deseas darlo de baja de todos modos?",
                        "Cliente con deuda", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (rDeuda != MessageBoxResult.Yes) return;
                }
                else
                {
                    var rConf = MessageBox.Show($"¿Dar de baja al cliente '{cli.Nombre}'?\nPodrás consultarlo y reactivarlo desde el filtro 'Dados de baja'.",
                        "Baja de Cliente", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (rConf != MessageBoxResult.Yes) return;
                }
            }

            bool nuevoEstado = !cli.Activo;
            var resultadoEstado = _repo.CambiarEstadoCliente(cli.Id, nuevoEstado);
            if (!resultadoEstado.Exitoso)
            {
                MessageBox.Show(resultadoEstado.Mensaje, "Clientes", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (nuevoEstado)
                _bitacora.ClientesDadosDeBajaIds.Remove(cli.Id);
            else
                _bitacora.ClientesDadosDeBajaIds.Add(cli.Id);

            if (nuevoEstado)
                MessageBox.Show($"Cliente '{cli.Nombre}' reactivado (Alta).", "Alta de Cliente", MessageBoxButton.OK, MessageBoxImage.Information);

            GuardarBitacora();
            CargarClientes();
        }

        private void BtnLimpiarCliente_Click(object sender, RoutedEventArgs e) => LimpiarFormularioCliente();

        private void LimpiarFormularioCliente()
        {
            _clienteEnEdicion = null;
            TxtTituloFormCliente.Text = "Alta de Cliente a Crédito";
            BtnGuardarCliente.Content = "Agregar Cliente";
            TxtCliNombre.Clear();
            TxtCliTel.Clear();
            TxtCliLimite.Text = "500.00";
        }

        // Flujo de Abonos por Ticket específico
        private void BtnAbrirAbonoClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;

            var ticketsPendientes = _bitacora.TicketsFiadosClientes
                .Where(t => t.ClienteId == cli.Id && t.SaldoPendiente > 0m)
                .OrderBy(t => t.Fecha)
                .Select(t => new TicketClienteSelectorItem(t))
                .ToList();

            if (ticketsPendientes.Count == 0 && cli.SaldoActual <= 0m)
            {
                MessageBox.Show($"El cliente '{cli.Nombre}' no tiene tickets fiados pendientes de pago.", "Sin adeudo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _clienteAbonoActivo = cli;
            TxtCliSeleccionadoNombre.Text = $"{cli.Nombre}  (Deuda total: {cli.SaldoActual:C2})";
            CboTicketClienteAbono.ItemsSource = ticketsPendientes;
            if (ticketsPendientes.Count > 0)
                CboTicketClienteAbono.SelectedIndex = 0;

            CboMetodoAbonoCliente.SelectedIndex = 0;
            TxtNotaAbonoCliente.Clear();
            PanelAbonoCliente.Visibility = Visibility.Visible;
            TxtMontoAbonoCliente.Focus();
            TxtMontoAbonoCliente.SelectAll();
        }

        private void BtnCerrarPanelAbonoCliente_Click(object sender, RoutedEventArgs e)
        {
            _clienteAbonoActivo = null;
            PanelAbonoCliente.Visibility = Visibility.Collapsed;
        }

        private void CboTicketClienteAbono_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CboTicketClienteAbono.SelectedItem is TicketClienteSelectorItem sel)
            {
                TxtSaldoTicketClienteInfo.Text = $"Saldo del ticket {sel.Ticket.Folio}: {sel.Ticket.SaldoPendiente:C2}";
                TxtMontoAbonoCliente.Text = sel.Ticket.SaldoPendiente.ToString("0.00", CultureInfo.InvariantCulture);
            }
            else
            {
                TxtSaldoTicketClienteInfo.Text = "Saldo del ticket: $0.00";
                TxtMontoAbonoCliente.Text = "0.00";
            }
        }

        private void BtnConfirmarAbonoCliente_Click(object sender, RoutedEventArgs e)
        {
            if (_clienteAbonoActivo == null) return;

            if (CboTicketClienteAbono.SelectedItem is not TicketClienteSelectorItem sel)
            {
                MessageBox.Show("Selecciona el ticket pendiente al que se aplicará el abono.", "Abono a cliente", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!LeerDecimal(TxtMontoAbonoCliente.Text, out decimal monto) || monto <= 0m)
            {
                MessageBox.Show("Ingresa un monto válido mayor a $0.00.", "Abono a cliente", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtMontoAbonoCliente.Focus();
                return;
            }

            if (monto > sel.Ticket.SaldoPendiente)
            {
                MessageBox.Show($"El abono ({monto:C2}) no puede superar el saldo pendiente del ticket {sel.Ticket.Folio} ({sel.Ticket.SaldoPendiente:C2}).",
                    "Monto excedido", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtMontoAbonoCliente.Focus();
                TxtMontoAbonoCliente.SelectAll();
                return;
            }

            string metodo = ObtenerTextoCombo(CboMetodoAbonoCliente, "Efectivo");
            string nota = TxtNotaAbonoCliente.Text.Trim();
            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;

            var res = _repo.RegistrarMovimientoCliente(
                _clienteAbonoActivo.Id,
                "Abono",
                monto,
                $"Abono a ticket {sel.Ticket.Folio} ({metodo})",
                usuarioId);
            if (!res.Exitoso)
            {
                MessageBox.Show(res.Mensaje, "Abono a cliente", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            sel.Ticket.Abonado += monto;
            string folioAbono = $"ABO-{_bitacora.SiguienteFolioAbonoCliente:D4}";
            _bitacora.SiguienteFolioAbonoCliente++;

            decimal nuevoSaldoCliente = Math.Max(0m, _clienteAbonoActivo.SaldoActual - monto);
            string concepto = string.IsNullOrWhiteSpace(nota)
                ? $"Abono ({metodo}) a ticket {sel.Ticket.Folio}"
                : $"Abono ({metodo}) a {sel.Ticket.Folio} - {nota}";

            RegistrarBitacoraCliente(_clienteAbonoActivo.Id, folioAbono, concepto, 0m, monto, nuevoSaldoCliente);
            SincronizacionPosService.RegistrarFiadoLiquidadoReporte(
                folioAbono,
                _clienteAbonoActivo.Nombre,
                sel.Ticket.Folio,
                monto,
                metodo,
                sel.Ticket.SaldoPendiente <= 0m);

            MessageBox.Show(
                $"Abono aplicado al ticket {sel.Ticket.Folio}.\n" +
                $"Saldo restante del ticket: {sel.Ticket.SaldoPendiente:C2}" +
                (metodo == "Efectivo" ? "\nEl ingreso se sumó al Efectivo en Caja del turno actual." : ""),
                "Abono registrado", MessageBoxButton.OK, MessageBoxImage.Information);

            BtnCerrarPanelAbonoCliente_Click(sender, e);
            CargarClientes();
        }

        private void BtnEstadoCuentaClienteFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemClienteUI cli }) return;

            var movimientos = _bitacora.MovimientosClientes
                .Where(m => m.ClienteId == cli.Id)
                .OrderBy(m => m.Fecha)
                .ToList();

            var dlg = new Window
            {
                Title = $"Estado de Cuenta - {cli.Nombre}",
                Width = 900,
                Height = 560,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCE6DE")),
                FontFamily = FontFamily
            };

            var card = new Border
            {
                Margin = new Thickness(14),
                Padding = new Thickness(16),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F1")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new DockPanel { LastChildFill = false };
            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = $"Estado de Cuenta: {cli.Nombre}",
                FontSize = 18,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"))
            });
            info.Children.Add(new TextBlock
            {
                Text = $"Tel/Ref: {cli.TelefonoTexto}  •  Límite: {cli.LimiteCredito:C2}  •  Disponible: {cli.CreditoDisponible:C2}",
                FontSize = 12.5,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B6659"))
            });
            DockPanel.SetDock(info, Dock.Left);
            header.Children.Add(info);

            var badgeDeuda = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(cli.SaldoActual > 0 ? "#FAD9D9" : "#D6F2E1")),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 6, 14, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            badgeDeuda.Child = new TextBlock
            {
                Text = $"Adeudo Actual: {cli.SaldoActual:C2}",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(cli.SaldoActual > 0 ? "#A32B2B" : "#166D3B"))
            };
            DockPanel.SetDock(badgeDeuda, Dock.Right);
            header.Children.Add(badgeDeuda);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var listaMovs = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            foreach (var m in movimientos)
            {
                var row = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C4D6C8")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var rg = new Grid();
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115) });

                rg.Children.Add(ColTexto(m.FechaTexto, 0, false, "#4B6659"));
                rg.Children.Add(ColTexto(m.Folio, 1, true, "#143628"));
                rg.Children.Add(ColTexto(m.Concepto, 2, false, "#143628"));
                rg.Children.Add(ColTexto(m.Cargo > 0 ? $"+{m.Cargo:C2}" : "-", 3, m.Cargo > 0, "#A32B2B"));
                rg.Children.Add(ColTexto(m.Abono > 0 ? $"-{m.Abono:C2}" : "-", 4, m.Abono > 0, "#166D3B"));
                rg.Children.Add(ColTexto($"Saldo: {m.SaldoResultante:C2}", 5, true, "#143628"));
                row.Child = rg;
                listaMovs.Items.Add(row);
            }

            Grid.SetRow(listaMovs, 2);
            grid.Children.Add(listaMovs);

            var pie = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnImprimir = new Button { Content = "Imprimir Estado de Cuenta", Style = (Style)FindResource("BotonAzul"), Margin = new Thickness(0, 0, 10, 0) };
            btnImprimir.Click += (_, _) => ImprimirEstadoCuentaCliente(cli, movimientos);

            var btnCerrar = new Button { Content = "Cerrar", Style = (Style)FindResource("BotonSecundario") };
            btnCerrar.Click += (_, _) => dlg.Close();

            pie.Children.Add(btnImprimir);
            pie.Children.Add(btnCerrar);
            Grid.SetRow(pie, 4);
            grid.Children.Add(pie);

            card.Child = grid;
            dlg.Content = card;
            dlg.ShowDialog();
        }

        private static void ImprimirEstadoCuentaCliente(ItemClienteUI cli, List<RegistroCuentaMov> movimientos)
        {
            var pd = new PrintDialog();
            if (pd.ShowDialog() != true) return;

            var doc = new FlowDocument
            {
                PagePadding = new Thickness(40),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12
            };

            doc.Blocks.Add(new Paragraph(new Run("ESTADO DE CUENTA DE CLIENTE"))
            {
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 6)
            });

            doc.Blocks.Add(new Paragraph(new Run(
                $"Cliente: {cli.Nombre}\n" +
                $"Teléfono / Referencia: {cli.TelefonoTexto}\n" +
                $"Fecha de emisión: {DateTime.Now:dd/MM/yyyy HH:mm}\n" +
                $"Límite de crédito: {cli.LimiteCredito:C2}   |   Adeudo actual: {cli.SaldoActual:C2}   |   Disponible: {cli.CreditoDisponible:C2}"))
            {
                Margin = new Thickness(0, 0, 0, 14)
            });

            var tabla = new Table { CellSpacing = 0 };
            foreach (double w in new[] { 110d, 85d, 220d, 80d, 80d, 85d })
                tabla.Columns.Add(new TableColumn { Width = new GridLength(w) });

            var rg = new TableRowGroup();
            var headerRow = new TableRow { Background = Brushes.LightGray };
            foreach (var h in new[] { "Fecha", "Folio", "Detalle", "Cargo", "Abono", "Saldo" })
                headerRow.Cells.Add(new TableCell(new Paragraph(new Run(h)) { FontWeight = FontWeights.Bold }) { Padding = new Thickness(4) });
            rg.Rows.Add(headerRow);

            foreach (var m in movimientos)
            {
                var r = new TableRow();
                r.Cells.Add(new TableCell(new Paragraph(new Run(m.FechaTexto))) { Padding = new Thickness(4) });
                r.Cells.Add(new TableCell(new Paragraph(new Run(m.Folio))) { Padding = new Thickness(4) });
                r.Cells.Add(new TableCell(new Paragraph(new Run(m.Concepto))) { Padding = new Thickness(4) });
                r.Cells.Add(new TableCell(new Paragraph(new Run(m.Cargo.ToString("C2")))) { Padding = new Thickness(4) });
                r.Cells.Add(new TableCell(new Paragraph(new Run(m.Abono.ToString("C2")))) { Padding = new Thickness(4) });
                r.Cells.Add(new TableCell(new Paragraph(new Run(m.SaldoResultante.ToString("C2")))) { Padding = new Thickness(4) });
                rg.Rows.Add(r);
            }

            tabla.RowGroups.Add(rg);
            doc.Blocks.Add(tabla);
            pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, $"Estado_Cuenta_{cli.Nombre}");
        }

        // =========================================================================
        // 3. PESTAÑA CONTROL DE ENVASES (DEUDAS POR CLIENTE Y MODAL "CORTAR")
        // =========================================================================
        private void CargarDeudasEnvases()
        {
            var activas = _bitacora.DeudasEnvasesClientes
                .Where(d => d.CantidadDebida > 0m)
                .OrderByDescending(d => d.Fecha)
                .ToList();

            _deudasEnvases = activas.Select(d => new ItemDeudaEnvaseUI(d)).ToList();
            AplicarFiltroEnvases();
        }

        private void AplicarFiltroEnvases()
        {
            if (!IsLoaded || ListaDeudasEnvasesControl == null) return;

            string q = (TxtBuscarEnvase?.Text ?? string.Empty).Trim().ToLowerInvariant();
            var filtrados = string.IsNullOrEmpty(q)
                ? _deudasEnvases
                : _deudasEnvases.Where(d =>
                    d.EnvaseNombre.ToLowerInvariant().Contains(q) ||
                    d.ClienteNombre.ToLowerInvariant().Contains(q) ||
                    d.Descripcion.ToLowerInvariant().Contains(q)).ToList();

            ListaDeudasEnvasesControl.ItemsSource = filtrados;
            TxtSinEnvasesDebidos.Visibility = filtrados.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            decimal totalPiezas = filtrados.Sum(d => d.CantidadDebida);
            decimal valorTotal = filtrados.Sum(d => d.ValorAcumulado);

            TxtTotalVaciosTienda.Text = $"{totalPiezas:0.##} pzas";
            TxtValorTotalDepositos.Text = $"{valorTotal:C2}";
        }

        private void TxtBuscarEnvase_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltroEnvases();

        private void BtnCortarEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemDeudaEnvaseUI item }) return;

            var deuda = item.Registro;
            var dlg = new Window
            {
                Title = $"Cortar Deuda de Envase — {deuda.ClienteNombre}",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Owner = this,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCE6DE")),
                FontFamily = FontFamily
            };

            var card = new Border
            {
                Margin = new Thickness(16),
                Padding = new Thickness(20),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F7FAF7")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B7CCB9")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Cortar Deuda de Envase Retornable",
                FontSize = 17.5,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"))
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"Cliente: {deuda.ClienteNombre}  •  Envase: {deuda.EnvaseNombre}",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#164A63")),
                Margin = new Thickness(0, 3, 0, 12)
            });

            // Resumen de deuda
            var resumenBox = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE6C4")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E5B978")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 14)
            };
            resumenBox.Child = new TextBlock
            {
                Text = $"Cantidad debida: {deuda.CantidadDebida:0.##} pzas   |   Depósito unitario: {deuda.PrecioDeposito:C2}   |   Valor acumulado: {deuda.ValorAcumulado:C2}",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9C4E00")),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(resumenBox);

            // Cantidad a cortar + observación
            var gridCant = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            gridCant.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            gridCant.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            gridCant.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pCant = new StackPanel();
            pCant.Children.Add(new TextBlock { Text = "Cantidad a cortar *:", Style = (Style)FindResource("EtiquetaCampo") });
            var txtCantCortar = new TextBox { Style = (Style)FindResource("CampoTexto"), Text = deuda.CantidadDebida.ToString("0.##", CultureInfo.InvariantCulture) };
            pCant.Children.Add(txtCantCortar);
            Grid.SetColumn(pCant, 0);

            var pObs = new StackPanel();
            pObs.Children.Add(new TextBlock { Text = "Observación (opcional):", Style = (Style)FindResource("EtiquetaCampo") });
            var txtObsCortar = new TextBox { Style = (Style)FindResource("CampoTexto"), Tag = "Ej. Entregó cartón completo / envase extraviado..." };
            pObs.Children.Add(txtObsCortar);
            Grid.SetColumn(pObs, 2);

            gridCant.Children.Add(pCant);
            gridCant.Children.Add(pObs);
            stack.Children.Add(gridCant);

            // Opción 1: Devolución física de envases
            var btnDevolucionFisica = new Button
            {
                Content = "1. Devolución física de envases (Saldar sin cobro)",
                Style = (Style)FindResource("BotonVerde"),
                Height = 42,
                Margin = new Thickness(0, 4, 0, 8)
            };

            // Opción 2: Envases perdidos / Cobrar
            var btnCobrarPerdidos = new Button
            {
                Content = $"2. Envases perdidos / Cobrar depósito ({deuda.ValorAcumulado:C2})",
                Style = (Style)FindResource("BotonAmbar"),
                Height = 42,
                Margin = new Thickness(0, 0, 0, 12)
            };

            txtCantCortar.TextChanged += (_, _) =>
            {
                if (LeerDecimal(txtCantCortar.Text, out decimal c) && c > 0m)
                    btnCobrarPerdidos.Content = $"2. Envases perdidos / Cobrar depósito ({(c * deuda.PrecioDeposito):C2})";
            };

            bool ValidarCantidadCortar(out decimal cant)
            {
                if (!LeerDecimal(txtCantCortar.Text, out cant) || cant <= 0m || cant % 1m != 0m)
                {
                    MessageBox.Show("Ingresa una cantidad entera válida mayor a 0.", "Cortar Envase", MessageBoxButton.OK, MessageBoxImage.Warning);
                    txtCantCortar.Focus();
                    return false;
                }
                if (cant > deuda.CantidadDebida)
                {
                    MessageBox.Show($"La cantidad ({cant:0}) no puede exceder los envases debidos ({deuda.CantidadDebida:0}).", "Cortar Envase", MessageBoxButton.OK, MessageBoxImage.Warning);
                    txtCantCortar.Focus();
                    return false;
                }
                return true;
            }

            btnDevolucionFisica.Click += (_, _) =>
            {
                if (!ValidarCantidadCortar(out decimal cant)) return;

                int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
                if (deuda.ProductoIdBd > 0)
                {
                    var resultado = _repo.RegistrarMovimientoEnvase(deuda.ProductoIdBd, "DevueltoFisico", cant, usuarioId, deuda.ClienteId);
                    if (!resultado.Exitoso)
                    {
                        MessageBox.Show(resultado.Mensaje, "Cortar Envase", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                if (deuda.CatalogoEnvaseId.HasValue)
                {
                    _bitacora.StockVaciosPorCatalogoId.TryGetValue(deuda.CatalogoEnvaseId.Value, out decimal actual);
                    _bitacora.StockVaciosPorCatalogoId[deuda.CatalogoEnvaseId.Value] = actual + cant;
                }

                deuda.CantidadDebida -= cant;
                string obs = txtObsCortar.Text.Trim();
                _bitacora.MovimientosEnvases.Add(new RegistroEnvaseMov
                {
                    Fecha = DateTime.Now,
                    Envase = $"{deuda.EnvaseNombre} ({deuda.ClienteNombre})",
                    Tipo = "Devolución física",
                    Cantidad = cant,
                    ReembolsoEfectivo = 0m,
                    Motivo = string.IsNullOrWhiteSpace(obs) ? $"Devolución física de {deuda.ClienteNombre} (sin cobro)" : obs
                });

                GuardarBitacora();
                CargarDeudasEnvases();
                MessageBox.Show($"Devolución física registrada: {cant:0}x {deuda.EnvaseNombre} de '{deuda.ClienteNombre}'.",
                    "Deuda de envase saldada", MessageBoxButton.OK, MessageBoxImage.Information);
                dlg.Close();
            };

            btnCobrarPerdidos.Click += (_, _) =>
            {
                if (!ValidarCantidadCortar(out decimal cant)) return;

                int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
                decimal importeCobro = cant * deuda.PrecioDeposito;

                if (deuda.ProductoIdBd > 0)
                {
                    var resultado = _repo.RegistrarMovimientoEnvase(deuda.ProductoIdBd, "CobradoPerdida", cant, usuarioId, deuda.ClienteId);
                    if (!resultado.Exitoso)
                    {
                        MessageBox.Show(resultado.Mensaje, "Cortar Envase", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    importeCobro = resultado.MontoCobrado;
                }

                // Registra ingreso en caja
                RegistrarIngresoEfectivoCaja(importeCobro, $"Cobro envases perdidos ({cant:0}x {deuda.EnvaseNombre}) - {deuda.ClienteNombre}", usuarioId);

                deuda.CantidadDebida -= cant;
                string obs = txtObsCortar.Text.Trim();
                _bitacora.MovimientosEnvases.Add(new RegistroEnvaseMov
                {
                    Fecha = DateTime.Now,
                    Envase = $"{deuda.EnvaseNombre} ({deuda.ClienteNombre})",
                    Tipo = "Envases perdidos / Cobrado",
                    Cantidad = cant,
                    ReembolsoEfectivo = -importeCobro, // Ingreso a caja
                    Motivo = string.IsNullOrWhiteSpace(obs) ? $"Cobro depósito ({importeCobro:C2}) a {deuda.ClienteNombre}" : obs
                });

                GuardarBitacora();
                CargarDeudasEnvases();
                MessageBox.Show($"Se cobró {importeCobro:C2} por {cant:0}x {deuda.EnvaseNombre} perdidos de '{deuda.ClienteNombre}' y se cerró la deuda.",
                    "Envases cobrados", MessageBoxButton.OK, MessageBoxImage.Information);
                dlg.Close();
            };

            var btnCancelar = new Button { Content = "Cancelar", Style = (Style)FindResource("BotonSecundario"), HorizontalAlignment = HorizontalAlignment.Right };
            btnCancelar.Click += (_, _) => dlg.Close();

            stack.Children.Add(btnDevolucionFisica);
            stack.Children.Add(btnCobrarPerdidos);
            stack.Children.Add(btnCancelar);

            card.Child = stack;
            dlg.Content = card;
            dlg.ShowDialog();
        }

        // =========================================================================
        // CÁLCULO DE EFECTIVO DISPONIBLE EN CAJA Y MOVIMIENTOS DE GAVETA
        // =========================================================================
        private decimal ObtenerEfectivoDisponibleEnCaja()
        {
            decimal fondoInicial = 0m;
            DateTime apertura = DateTime.Today;

            try
            {
                var metodoCorte = _repoVentas.GetType().GetMethods()
                    .FirstOrDefault(m => m.GetParameters().Length == 0 &&
                                         (m.Name.Contains("CorteActivo", StringComparison.OrdinalIgnoreCase) ||
                                          m.Name.Contains("CorteAbierto", StringComparison.OrdinalIgnoreCase)));

                object? corte = metodoCorte?.Invoke(_repoVentas, null);
                if (corte is CorteCaja cc)
                {
                    fondoInicial = cc.MontoInicial;
                    if (DateTime.TryParse(cc.FechaApertura, out var dt))
                        apertura = dt;
                }
            }
            catch { }

            decimal ventasEfectivoTurno = 0m;
            try
            {
                var metodoVentas = _repoVentas.GetType().GetMethods()
                    .FirstOrDefault(m => m.GetParameters().Length == 0 &&
                                         (m.Name.Contains("Ventas", StringComparison.OrdinalIgnoreCase) ||
                                          m.Name.Contains("Tickets", StringComparison.OrdinalIgnoreCase)));

                if (metodoVentas?.Invoke(_repoVentas, null) is System.Collections.IEnumerable listaVentas)
                {
                    foreach (var v in listaVentas)
                    {
                        bool cancelada = LeerPropiedad<bool?>(v, "Cancelada") ?? false;
                        if (cancelada) continue;

                        string metodo = LeerPropiedad<string>(v, "MetodoPago") ?? "";
                        if (!metodo.Contains("Efectivo", StringComparison.OrdinalIgnoreCase)) continue;

                        object? rawFecha = v.GetType().GetProperty("Fecha")?.GetValue(v)
                                           ?? v.GetType().GetProperty("FechaVenta")?.GetValue(v);
                        if (rawFecha != null && DateTime.TryParse(rawFecha.ToString(), out var fv) && fv >= apertura)
                        {
                            ventasEfectivoTurno += LeerPropiedad<decimal?>(v, "Total") ?? 0m;
                        }
                    }
                }
            }
            catch { }

            decimal abonosClientesEf = _bitacora.MovimientosClientes
                .Where(m => m.Fecha >= apertura && m.Abono > 0m && m.Concepto.Contains("Efectivo", StringComparison.OrdinalIgnoreCase))
                .Sum(m => m.Abono);

            decimal pagosProveedoresEf = _bitacora.MovimientosProveedores
                .Where(m => m.Fecha >= apertura && m.Abono > 0m && m.Concepto.Contains("Efectivo", StringComparison.OrdinalIgnoreCase))
                .Sum(m => m.Abono);

            decimal netosEnvasesEf = _bitacora.MovimientosEnvases
                .Where(m => m.Fecha >= apertura)
                .Sum(m => m.ReembolsoEfectivo); // positivo = salida, negativo = ingreso por cobro perdido

            return Math.Max(0m, fondoInicial + ventasEfectivoTurno + abonosClientesEf - pagosProveedoresEf - netosEnvasesEf);
        }

        private static void RegistrarSalidaEfectivoCaja(decimal monto, string concepto, int usuarioId)
        {
            var ops = new RepositorioOperacionesAvanzadas();
            _ = InvocarMetodoOpcional(ops, "RegistrarRetiroEfectivo", monto, concepto, usuarioId)
                || InvocarMetodoOpcional(ops, "RegistrarMovimientoCaja", "Retiro", monto, concepto, usuarioId)
                || InvocarMetodoOpcional(ops, "RegistrarGasto", concepto, monto, usuarioId);
        }

        private static void RegistrarIngresoEfectivoCaja(decimal monto, string concepto, int usuarioId)
        {
            var ops = new RepositorioOperacionesAvanzadas();
            _ = InvocarMetodoOpcional(ops, "RegistrarIngresoEfectivo", monto, concepto, usuarioId)
                || InvocarMetodoOpcional(ops, "RegistrarMovimientoCaja", "Ingreso", monto, concepto, usuarioId);
        }

        // =========================================================================
        // UTILIDADES, PERSISTENCIA Y MODELOS DE PRESENTACIÓN
        // =========================================================================
        private static bool LeerDecimal(string? texto, out decimal valor)
        {
            string limpio = (texto ?? string.Empty).Trim().Replace("$", "").Replace(',', '.');
            return decimal.TryParse(limpio, NumberStyles.Any, CultureInfo.InvariantCulture, out valor);
        }

        private static string ObtenerTextoCombo(ComboBox combo, string defecto)
        {
            if (combo.SelectedItem is ComboBoxItem cbi)
                return cbi.Content?.ToString() ?? defecto;
            return combo.SelectedItem?.ToString() ?? defecto;
        }

        private static bool InvocarMetodoOpcional(object destino, string nombreMetodo, params object[] args)
        {
            try
            {
                var metodo = destino.GetType().GetMethods()
                    .FirstOrDefault(m => m.Name == nombreMetodo && m.GetParameters().Length == args.Length);
                if (metodo == null) return false;
                metodo.Invoke(destino, args);
                return true;
            }
            catch { return false; }
        }

        private static T? LeerPropiedad<T>(object obj, string propName)
        {
            var prop = obj.GetType().GetProperty(propName);
            if (prop == null) return default;
            var val = prop.GetValue(obj);
            return val is T typed ? typed : default;
        }

        private void RegistrarBitacoraProveedor(int provId, string folio, string concepto, decimal cargo, decimal abono, decimal saldo)
        {
            _bitacora.MovimientosProveedores.Add(new RegistroCuentaMov
            {
                ProveedorId = provId,
                Fecha = DateTime.Now,
                Folio = folio,
                Concepto = concepto,
                Cargo = cargo,
                Abono = abono,
                SaldoResultante = saldo
            });
            GuardarBitacora();
        }

        private void RegistrarBitacoraCliente(int cliId, string folio, string concepto, decimal cargo, decimal abono, decimal saldo)
        {
            _bitacora.MovimientosClientes.Add(new RegistroCuentaMov
            {
                ClienteId = cliId,
                Fecha = DateTime.Now,
                Folio = folio,
                Concepto = concepto,
                Cargo = cargo,
                Abono = abono,
                SaldoResultante = saldo
            });
            GuardarBitacora();
        }

        private static DatosBitacoraCuentas CargarBitacora()
        {
            try
            {
                if (File.Exists(RutaBitacora))
                    return JsonSerializer.Deserialize<DatosBitacoraCuentas>(File.ReadAllText(RutaBitacora)) ?? new DatosBitacoraCuentas();
            }
            catch { }
            return new DatosBitacoraCuentas();
        }

        private void GuardarBitacora() => GuardarBitacoraEstatica(_bitacora);

        private static void GuardarBitacoraEstatica(DatosBitacoraCuentas bitacora)
        {
            try
            {
                string? dir = Path.GetDirectoryName(RutaBitacora);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(bitacora, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(RutaBitacora, json);
            }
            catch { }
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        // Modelos de presentación
        private sealed class ItemProveedorUI : INotifyPropertyChanged
        {
            public Proveedor Entidad { get; }
            public bool Activo { get; }
            public int TicketsPendientesCount { get; }

            public ItemProveedorUI(Proveedor entidad, bool activo, int ticketsPendientesCount)
            {
                Entidad = entidad;
                Activo = activo;
                TicketsPendientesCount = ticketsPendientesCount;
            }

            public int Id => Entidad.Id;
            public string Empresa => Entidad.Empresa;
            public string Nombre => Entidad.Nombre;
            public string Telefono => Entidad.Telefono;
            public string ContactoTexto => string.IsNullOrWhiteSpace(Nombre) ? "Sin contacto" : Nombre;
            public string TelefonoTexto => string.IsNullOrWhiteSpace(Telefono) ? "N/D" : Telefono;
            public decimal SaldoPendiente => Entidad.SaldoPendiente;

            public string ResumenTicketsTexto => TicketsPendientesCount == 0
                ? "Sin tickets pendientes"
                : $"{TicketsPendientesCount} ticket(s) pendiente(s) de pago";

            public string TextoEstatus => Activo ? "Activo" : "Baja";
            public string TextoBotonAltaBaja => Activo ? "Baja" : "Alta";
            public Brush FondoEstatus => new SolidColorBrush((Color)ColorConverter.ConvertFromString(Activo ? "#D6F2E1" : "#FAD9D9"));
            public Brush ColorEstatus => new SolidColorBrush((Color)ColorConverter.ConvertFromString(Activo ? "#166D3B" : "#A32B2B"));

            public bool TieneSaldo => SaldoPendiente > 0m && SaldoPendiente < 2000m;
            public bool SaldoAlto => SaldoPendiente >= 2000m;

            public void NotificarCambios() => OnPropertyChanged(string.Empty);
            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }

        private sealed class ItemClienteUI : INotifyPropertyChanged
        {
            public Cliente Entidad { get; }
            public bool Activo { get; }
            public int TicketsPendientesCount { get; }

            public ItemClienteUI(Cliente entidad, bool activo, int ticketsPendientesCount)
            {
                Entidad = entidad;
                Activo = activo;
                TicketsPendientesCount = ticketsPendientesCount;
            }

            public int Id => Entidad.Id;
            public string Nombre => Entidad.Nombre;
            public string Telefono => Entidad.Telefono;
            public string TelefonoTexto => string.IsNullOrWhiteSpace(Telefono) ? "N/D" : Telefono;
            public decimal LimiteCredito => Entidad.LimiteCredito;
            public decimal SaldoActual => Entidad.SaldoActual;
            public decimal CreditoDisponible => Math.Max(0m, LimiteCredito - SaldoActual);

            public string ResumenTicketsPendientesTexto => TicketsPendientesCount == 0
                ? "Al corriente"
                : $"{TicketsPendientesCount} ticket(s) fiado(s) pendiente(s)";

            public string TextoEstatus => Activo ? "Activo" : "Baja";
            public string TextoBotonAltaBaja => Activo ? "Baja" : "Alta";
            public Brush FondoEstatus => new SolidColorBrush((Color)ColorConverter.ConvertFromString(Activo ? "#D6F2E1" : "#FAD9D9"));
            public Brush ColorEstatus => new SolidColorBrush((Color)ColorConverter.ConvertFromString(Activo ? "#166D3B" : "#A32B2B"));

            public bool Supera80Porciento => SaldoActual > 0m && LimiteCredito > 0m && SaldoActual > (LimiteCredito * 0.80m);
            public bool TieneDeuda => SaldoActual > 0m && !Supera80Porciento;

            public void NotificarCambios() => OnPropertyChanged(string.Empty);
            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }

        private sealed class TicketClienteSelectorItem
        {
            public TicketFiadoCliente Ticket { get; }
            public TicketClienteSelectorItem(TicketFiadoCliente ticket) => Ticket = ticket;

            public string TextoSelector =>
                $"{Ticket.Folio}  •  {Ticket.Fecha:dd/MM/yyyy HH:mm}  •  Saldo: {Ticket.SaldoPendiente:C2}";
        }

        private sealed class ItemDeudaEnvaseUI
        {
            public DeudaEnvaseClienteRegistro Registro { get; }
            public ItemDeudaEnvaseUI(DeudaEnvaseClienteRegistro registro) => Registro = registro;

            public string EnvaseNombre => Registro.EnvaseNombre;
            public string ClienteNombre => Registro.ClienteNombre;
            public string Descripcion => Registro.Descripcion;
            public decimal PrecioDeposito => Registro.PrecioDeposito;
            public decimal CantidadDebida => Registro.CantidadDebida;
            public string CantidadDebidaTexto => $"{CantidadDebida:0.##} pzas";
            public decimal ValorAcumulado => CantidadDebida * PrecioDeposito;
            public string FechaFolioTexto => $"{Registro.FolioTicket} • {Registro.Fecha:dd/MM/yyyy HH:mm}";
        }

        // Clases de persistencia en bitacora_cuentas_envases.json
        private sealed class DatosBitacoraCuentas
        {
            public int SiguienteFolioPago { get; set; } = 1;
            public int SiguienteFolioCargoCliente { get; set; } = 1;
            public int SiguienteFolioAbonoCliente { get; set; } = 1;
            public int SiguienteIdCompraProv { get; set; } = 1;
            public int SiguienteIdTicketCliente { get; set; } = 1;
            public int SiguienteIdDeudaEnvase { get; set; } = 1;

            public HashSet<int> ProveedoresDadosDeBajaIds { get; set; } = new();
            public HashSet<int> ClientesDadosDeBajaIds { get; set; } = new();

            public List<CompraProveedorTicket> ComprasProveedores { get; set; } = new();
            public List<TicketFiadoCliente> TicketsFiadosClientes { get; set; } = new();
            public List<DeudaEnvaseClienteRegistro> DeudasEnvasesClientes { get; set; } = new();

            public List<RegistroCuentaMov> MovimientosProveedores { get; set; } = new();
            public List<RegistroCuentaMov> MovimientosClientes { get; set; } = new();
            public Dictionary<int, decimal> StockVaciosPorCatalogoId { get; set; } = new();
            public List<RegistroEnvaseMov> MovimientosEnvases { get; set; } = new();
        }

        private sealed class CompraProveedorTicket
        {
            public int Id { get; set; }
            public int ProveedorId { get; set; }
            public string FolioTicket { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public string Concepto { get; set; } = string.Empty;
            public decimal Total { get; set; }
            public decimal Abonado { get; set; }
            public decimal SaldoPendiente => Math.Max(0m, Total - Abonado);
        }

        private sealed class TicketFiadoCliente
        {
            public int Id { get; set; }
            public int ClienteId { get; set; }
            public string Folio { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }
            public string Concepto { get; set; } = string.Empty;
            public decimal Total { get; set; }
            public decimal Abonado { get; set; }
            public decimal SaldoPendiente => Math.Max(0m, Total - Abonado);
        }

private sealed class DeudaEnvaseClienteRegistro
        {
            public int Id { get; set; }
            public int ClienteId { get; set; }
            public string ClienteNombre { get; set; } = string.Empty;
            public int? CatalogoEnvaseId { get; set; }
            public int ProductoIdBd { get; set; }
            public string EnvaseNombre { get; set; } = string.Empty;
            public string Descripcion { get; set; } = string.Empty;
            public decimal PrecioDeposito { get; set; }
            public decimal CantidadDebida { get; set; }
            public string FolioTicket { get; set; } = string.Empty;
            public DateTime Fecha { get; set; }

            [System.Text.Json.Serialization.JsonIgnore]
            public decimal ValorAcumulado => CantidadDebida * PrecioDeposito;
        }

        private sealed class RegistroCuentaMov
        {
            public int ProveedorId { get; set; }
            public int ClienteId { get; set; }
            public DateTime Fecha { get; set; }
            public string Folio { get; set; } = string.Empty;
            public string Concepto { get; set; } = string.Empty;
            public decimal Cargo { get; set; }
            public decimal Abono { get; set; }
            public decimal SaldoResultante { get; set; }
            public string FechaTexto => Fecha.ToString("dd/MM/yyyy HH:mm");
        }

        private sealed class RegistroEnvaseMov
        {
            public DateTime Fecha { get; set; }
            public string Envase { get; set; } = string.Empty;
            public string Tipo { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            public decimal ReembolsoEfectivo { get; set; }
            public string Motivo { get; set; } = string.Empty;
        }
    }
}