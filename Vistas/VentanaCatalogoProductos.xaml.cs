using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MiPOS.Datos;
using MiPOS.Modelos;
using MiPOS.Servicios;

namespace MiPOS.Vistas
{
    public partial class VentanaCatalogoProductos : Window
    {
        private readonly RepositorioProductos _repoProductos = new();
        private readonly RepositorioMovimientosInventario _repoMovimientos = new();

        private List<ItemCatalogoProducto> _todosLosProductos = new();
        private ItemCatalogoProducto? _productoSeleccionado;
        private ItemEnvaseRetornable? _envaseEnEdicion;
        private bool _cargandoDetalle;
        private string _tabActiva = "Productos";

        private readonly List<string> _categorias = new()
        {
            "General / Abarrotes",
            "Bebidas",
            "Lácteos",
            "Panadería",
            "Botanas y Galletas",
            "Frutas y Verduras",
            "Limpieza y Hogar"
        };

        private readonly List<string> _proveedores = new()
        {
            "Sin proveedor",
            "Proveedor General",
            "Distribuidora Alianza",
            "Bebidas Nacionales",
            "Lácteos del Sur"
        };

        public VentanaCatalogoProductos()
        {
            InitializeComponent();

            Loaded += VentanaCatalogoProductos_Loaded;
            InicializarSelectores();

            CatalogoEnvasesService.EnvasesActualizados += OnEnvasesActualizadosGlobal;
            SincronizacionPosService.InventarioActualizado += OnInventarioActualizadoGlobal;
            SincronizacionPosService.ProveedoresActualizados += OnProveedoresActualizadosGlobal;

            Closed += (_, _) =>
            {
                CatalogoEnvasesService.EnvasesActualizados -= OnEnvasesActualizadosGlobal;
                SincronizacionPosService.InventarioActualizado -= OnInventarioActualizadoGlobal;
                SincronizacionPosService.ProveedoresActualizados -= OnProveedoresActualizadosGlobal;
            };

            MostrarPestana("Productos");
        }

        private void VentanaCatalogoProductos_Loaded(object sender, RoutedEventArgs e)
        {
            CargarCatalogo();
            RefrescarMermasCatalogo();
            RefrescarCanceladosCatalogo();
            RefrescarTablaEnvases();
            TxtBuscarCatalogo.Focus();
        }

        // =========================================================================
        // NAVEGACIÓN ENTRE PESTAÑAS (PRODUCTOS / MERMAS / CANCELADOS / ENVASES)
        // =========================================================================
        private void BtnTabProductos_Click(object sender, RoutedEventArgs e)
        {
            MostrarPestana("Productos");
            TxtBuscarCatalogo.Focus();
        }

        private void BtnTabMermas_Click(object sender, RoutedEventArgs e)
        {
            RefrescarMermasCatalogo();
            MostrarPestana("Mermas");
            TxtBuscarMermaCatalogo.Focus();
        }

        private void BtnTabCancelados_Click(object sender, RoutedEventArgs e)
        {
            RefrescarCanceladosCatalogo();
            MostrarPestana("Cancelados");
            TxtBuscarCanceladosCatalogo.Focus();
        }

        private void BtnTabEnvases_Click(object sender, RoutedEventArgs e)
        {
            MostrarPestana("Envases");
            TxtEnvaseNombre.Focus();
        }

        private void MostrarPestana(string nombre)
        {
            _tabActiva = nombre;

            PanelVistaProductos.Visibility = nombre == "Productos" ? Visibility.Visible : Visibility.Collapsed;
            PanelVistaMermas.Visibility = nombre == "Mermas" ? Visibility.Visible : Visibility.Collapsed;
            PanelVistaCancelados.Visibility = nombre == "Cancelados" ? Visibility.Visible : Visibility.Collapsed;
            PanelVistaEnvases.Visibility = nombre == "Envases" ? Visibility.Visible : Visibility.Collapsed;

            BtnTabProductos.Style = (Style)FindResource(nombre == "Productos" ? "BotonTabActivo" : "BotonTabInactivo");
            BtnTabMermas.Style = (Style)FindResource(nombre == "Mermas" ? "BotonTabActivo" : "BotonTabInactivo");
            BtnTabEnvases.Style = (Style)FindResource(nombre == "Envases" ? "BotonTabActivo" : "BotonTabInactivo");

            int totalCancelados = SincronizacionPosService.ObtenerArticulosCompraCancelados().Count;
            if (nombre == "Cancelados")
                BtnTabCancelados.Style = (Style)FindResource("BotonTabActivo");
            else if (totalCancelados > 0)
                BtnTabCancelados.Style = (Style)FindResource("BotonTabCanceladosAlerta");
            else
                BtnTabCancelados.Style = (Style)FindResource("BotonTabInactivo");
        }

        private void InicializarSelectores()
        {
            var catsFiltro = new List<string> { "Todas las categorías" };
            catsFiltro.AddRange(_categorias);
            CboFiltroCategoria.ItemsSource = catsFiltro;
            CboFiltroCategoria.SelectedIndex = 0;

            CboDetalleCategoria.ItemsSource = _categorias;
            CboDetalleCategoria.SelectedIndex = 0;

            RecargarProveedoresEnCombos();
            RecargarComboEnvasesDetalle();
        }

        private void RecargarProveedoresEnCombos()
        {
            var activos = SincronizacionPosService.ObtenerProveedoresActivos()
                .Select(p => p.Empresa)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var listaDetalle = new List<string>(_proveedores);
            foreach (var emp in activos)
            {
                if (!listaDetalle.Contains(emp, StringComparer.OrdinalIgnoreCase))
                    listaDetalle.Add(emp);
            }

            var provsFiltro = new List<string> { "Todos los proveedores" };
            provsFiltro.AddRange(listaDetalle.Where(p => p != "Sin proveedor"));
            CboFiltroProveedor.ItemsSource = provsFiltro;
            if (CboFiltroProveedor.SelectedIndex < 0) CboFiltroProveedor.SelectedIndex = 0;

            CboDetalleProveedor.ItemsSource = listaDetalle;
            if (CboDetalleProveedor.SelectedIndex < 0) CboDetalleProveedor.SelectedIndex = 0;
        }

        private void OnInventarioActualizadoGlobal()
        {
            Dispatcher.Invoke(() =>
            {
                CargarCatalogo();
                RefrescarMermasCatalogo();
                RefrescarCanceladosCatalogo();
            });
        }

        private void OnProveedoresActualizadosGlobal()
        {
            Dispatcher.Invoke(RecargarProveedoresEnCombos);
        }

        private void OnEnvasesActualizadosGlobal()
        {
            Dispatcher.Invoke(() =>
            {
                int? idActual = CboDetalleEnvase.SelectedValue as int?;
                RecargarComboEnvasesDetalle(idActual);
                RefrescarTablaEnvases();
            });
        }

        private void RecargarComboEnvasesDetalle(int? seleccionarId = null)
        {
            var activos = CatalogoEnvasesService.ObtenerActivos();
            CboDetalleEnvase.ItemsSource = activos;

            if (seleccionarId.HasValue && activos.Any(x => x.Id == seleccionarId.Value))
                CboDetalleEnvase.SelectedValue = seleccionarId.Value;
            else if (activos.Count > 0)
                CboDetalleEnvase.SelectedIndex = 0;

            ActualizarTextoDepositoEnvase();
        }

        // =========================================================================
        // PESTAÑA 1: CONSULTA, FILTROS Y SEMÁFORO DE PRODUCTOS
        // =========================================================================
        private void CargarCatalogo()
        {
            var previos = _todosLosProductos.ToDictionary(x => x.Entidad.Id, x => x);
            var productosRepo = _repoProductos.ObtenerTodosIncluyendoBajas("") ?? new List<Producto>();

            _todosLosProductos = productosRepo.Select(p =>
            {
                if (previos.TryGetValue(p.Id, out var existente))
                {
                    existente.Entidad = p;
                    existente.Activo = p.Activo;
                    existente.NotificarCambios();
                    return existente;
                }
                return new ItemCatalogoProducto(p);
            }).ToList();

            AplicarFiltros();
        }

        private void AplicarFiltros()
        {
            if (!IsLoaded || GridCatalogo == null) return;

            string filtro = (TxtBuscarCatalogo?.Text ?? string.Empty).Trim().ToLowerInvariant();
            string catSel = CboFiltroCategoria?.SelectedItem?.ToString() ?? "Todas las categorías";
            string provSel = CboFiltroProveedor?.SelectedItem?.ToString() ?? "Todos los proveedores";
            bool soloStockBajo = ChkSoloStockBajo?.IsChecked == true;
            bool proximosCaducar = ChkProximosCaducar?.IsChecked == true;
            bool incluirInactivos = ChkIncluirInactivos?.IsChecked == true;

            var lista = _todosLosProductos.Where(p =>
            {
                bool coincideTexto = string.IsNullOrWhiteSpace(filtro)
                    || (p.CodigoBarras?.ToLowerInvariant().Contains(filtro) ?? false)
                    || (p.Nombre?.ToLowerInvariant().Contains(filtro) ?? false)
                    || p.Categoria.ToLowerInvariant().Contains(filtro);

                bool coincideCat = catSel == "Todas las categorías" ||
                                   string.Equals(p.Categoria, catSel, StringComparison.OrdinalIgnoreCase);

                bool coincideProv = provSel == "Todos los proveedores" ||
                                    string.Equals(p.Proveedor, provSel, StringComparison.OrdinalIgnoreCase);

                bool cumpleStock = !soloStockBajo || p.StockActual <= p.StockMinimo;

                bool cumpleCaducidad = !proximosCaducar ||
                                       (p.ControlaCaducidad && p.FechaCaducidad.HasValue &&
                                        p.FechaCaducidad.Value.Date <= DateTime.Today.AddDays(15));

                bool cumpleEstado = incluirInactivos || p.Activo;

                return coincideTexto && coincideCat && coincideProv && cumpleStock && cumpleCaducidad && cumpleEstado;
            }).ToList();

            GridCatalogo.ItemsSource = lista;

            int stockBajoCount = _todosLosProductos.Count(p => p.Activo && p.StockActual <= p.StockMinimo);
            TxtResumenCatalogo.Text = $"Productos mostrados: {lista.Count} de {_todosLosProductos.Count}";
            TxtAlertaInventario.Text = $"• Stock bajo: {stockBajoCount}";

            if (lista.Count > 0 && (_productoSeleccionado == null || !lista.Contains(_productoSeleccionado)))
            {
                GridCatalogo.SelectedIndex = 0;
            }
        }

        private void TxtBuscarCatalogo_TextChanged(object sender, TextChangedEventArgs e) => AplicarFiltros();

        private void TxtBuscarCatalogo_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            string sku = TxtBuscarCatalogo.Text.Trim();
            if (string.IsNullOrEmpty(sku)) return;

            var exacto = _todosLosProductos.FirstOrDefault(p =>
                string.Equals(p.CodigoBarras, sku, StringComparison.OrdinalIgnoreCase));

            if (exacto != null)
            {
                if (!exacto.Activo && ChkIncluirInactivos.IsChecked != true)
                    ChkIncluirInactivos.IsChecked = true;

                GridCatalogo.SelectedItem = exacto;
                GridCatalogo.ScrollIntoView(exacto);
                TxtDetalleNombre.Focus();
                TxtDetalleNombre.SelectAll();
            }
        }

        private void FiltroCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) AplicarFiltros(); }
        private void FiltroCatalogo_Changed(object sender, RoutedEventArgs e) => AplicarFiltros();
        private void BtnRefrescar_Click(object sender, RoutedEventArgs e) => CargarCatalogo();

        // =========================================================================
        // PESTAÑA 1: DETALLE Y EDICIÓN COMPLETA DEL PRODUCTO
        // =========================================================================
        private void GridCatalogo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridCatalogo.SelectedItem is not ItemCatalogoProducto item)
                return;

            _cargandoDetalle = true;
            _productoSeleccionado = item;

            TxtDetalleCodigo.Text = item.CodigoBarras;
            TxtDetalleNombre.Text = item.Nombre;
            SeleccionarComboTexto(CboDetalleUnidad, item.UnidadMedida);
            SeleccionarComboTexto(CboDetalleCategoria, item.Categoria);
            SeleccionarComboTexto(CboDetalleProveedor, item.Proveedor);

            TxtDetalleCosto.Text = item.CostoPromedio.ToString("0.00", CultureInfo.InvariantCulture);
            TxtDetallePrecio.Text = item.PrecioVenta.ToString("0.00", CultureInfo.InvariantCulture);
            ActualizarMargenDetalle();

            TxtDetalleStock.Text = $"{item.StockTexto} {item.UnidadMedida}";
            TxtDetalleStockMin.Text = item.StockMinimoTexto;

            ChkDetalleGranel.IsChecked = item.EsGranel;
            ChkDetalleCaducidad.IsChecked = item.ControlaCaducidad;
            PanelFechaCaducidadDetalle.IsEnabled = item.ControlaCaducidad;
            DpDetalleCaducidad.SelectedDate = item.FechaCaducidad;

            PanelEnvaseDetalleWrapper.Visibility = item.EsGranel ? Visibility.Collapsed : Visibility.Visible;
            ChkDetalleEnvase.IsChecked = !item.EsGranel && item.LlevaEnvase;
            PanelSelectorEnvaseDetalle.Visibility = ChkDetalleEnvase.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            RecargarComboEnvasesDetalle(item.EnvaseId);

            ChkProductoActivo.IsChecked = item.Activo;
            BtnToggleEstado.Content = item.Activo ? "Dar de Baja" : "Dar de Alta";

            _cargandoDetalle = false;
        }

        private void CalcularMargenDetalle_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_cargandoDetalle)
                ActualizarMargenDetalle();
        }

        private void ActualizarMargenDetalle()
        {
            if (TxtDetalleMargen == null || TxtDetalleCosto == null || TxtDetallePrecio == null)
                return;

            if (!LeerDecimal(TxtDetalleCosto.Text, out decimal costo) ||
                !LeerDecimal(TxtDetallePrecio.Text, out decimal venta))
            {
                TxtDetalleMargen.Text = "$0.00 (0.00%)";
                return;
            }

            decimal ganancia = venta - costo;
            decimal porcentaje = costo > 0 ? (ganancia / costo) * 100m : 0m;
            TxtDetalleMargen.Text = $"{ganancia:C2} ({porcentaje:0.00}%)";
        }

        private void CboDetalleUnidad_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_cargandoDetalle || _productoSeleccionado == null) return;
            string unidad = (CboDetalleUnidad.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "PZA";
            TxtDetalleStock.Text = $"{_productoSeleccionado.StockTexto} {unidad}";
        }

        private void ChkDetalleGranel_Changed(object sender, RoutedEventArgs e)
        {
            if (_cargandoDetalle) return;
            bool esGranel = ChkDetalleGranel.IsChecked == true;
            PanelEnvaseDetalleWrapper.Visibility = esGranel ? Visibility.Collapsed : Visibility.Visible;
            if (esGranel)
            {
                ChkDetalleEnvase.IsChecked = false;
                CboDetalleUnidad.SelectedIndex = 1; // KG
            }
        }

        private void ChkDetalleCaducidad_Changed(object sender, RoutedEventArgs e)
        {
            if (_cargandoDetalle) return;
            PanelFechaCaducidadDetalle.IsEnabled = ChkDetalleCaducidad.IsChecked == true;
            if (ChkDetalleCaducidad.IsChecked == true && !DpDetalleCaducidad.SelectedDate.HasValue)
                DpDetalleCaducidad.SelectedDate = DateTime.Today.AddDays(30);
        }

        private void ChkDetalleEnvase_Changed(object sender, RoutedEventArgs e)
        {
            if (_cargandoDetalle) return;
            bool activo = ChkDetalleEnvase.IsChecked == true;
            PanelSelectorEnvaseDetalle.Visibility = activo ? Visibility.Visible : Visibility.Collapsed;
            if (activo)
                RecargarComboEnvasesDetalle();
        }

        private void CboDetalleEnvase_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ActualizarTextoDepositoEnvase();
        }

        private void ActualizarTextoDepositoEnvase()
        {
            if (TxtImporteEnvaseDetalle == null) return;
            if (CboDetalleEnvase.SelectedItem is ItemEnvaseRetornable envase)
                TxtImporteEnvaseDetalle.Text = $"Importe de depósito en caja: {envase.PrecioDeposito:C2}";
            else
                TxtImporteEnvaseDetalle.Text = "Importe de depósito en caja: $0.00";
        }

        // =========================================================================
        // AJUSTE DE STOCK CON AUTORIZACIÓN DE ADMINISTRADOR
        // =========================================================================
        private void BtnAjustarStock_Click(object sender, RoutedEventArgs e)
        {
            if (_productoSeleccionado == null)
            {
                MessageBox.Show("Selecciona primero un producto de la tabla.", "Ajuste de stock", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza el ajuste manual de inventario para '{_productoSeleccionado.Nombre}'."))
                return;

            if (!MostrarDialogoAjusteStock(_productoSeleccionado, out decimal nuevoStock, out string motivo))
                return;

            decimal stockAnterior = _productoSeleccionado.StockActual;
            decimal diferencia = nuevoStock - stockAnterior;
            if (diferencia == 0) return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            if (diferencia > 0)
            {
                var resultado = _repoMovimientos.RegistrarIngresoMercancia(
                    productoId: _productoSeleccionado.Entidad.Id,
                    cantidad: diferencia,
                    costoUnitario: _productoSeleccionado.CostoPromedio,
                    usuarioId: usuarioId,
                    referenciaDocumento: $"AJUSTE: {motivo}",
                    proveedorNombre: _productoSeleccionado.Proveedor,
                    codigoLote: string.Empty,
                    fechaCaducidad: _productoSeleccionado.FechaCaducidad);
                if (!resultado.Exitoso)
                {
                    MessageBox.Show(resultado.Mensaje, "Ajuste de stock", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            else
            {
                var resultado = _repoMovimientos.RevertirStockPorCancelacionCompra(
                    _productoSeleccionado.Entidad.Id,
                    Math.Abs(diferencia));
                if (!resultado.Exitoso)
                {
                    MessageBox.Show(resultado.Mensaje, "Ajuste de stock", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            _productoSeleccionado.StockActual = nuevoStock;
            _productoSeleccionado.NotificarCambios();
            TxtDetalleStock.Text = $"{_productoSeleccionado.StockTexto} {_productoSeleccionado.UnidadMedida}";

            GridCatalogo.Items.Refresh();
            AplicarFiltros();

            MessageBox.Show(
                $"Stock actualizado correctamente.\n" +
                $"Producto: {_productoSeleccionado.Nombre}\n" +
                $"Anterior: {stockAnterior}  →  Nuevo: {nuevoStock}\n" +
                $"Motivo: {motivo}",
                "Ajuste de inventario", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private bool MostrarDialogoAjusteStock(ItemCatalogoProducto prod, out decimal nuevoStock, out string motivo)
        {
            nuevoStock = prod.StockActual;
            motivo = string.Empty;

            var dlg = new Window
            {
                Title = "Ajuste Manual de Inventario",
                Width = 430,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF")),
                FontFamily = FontFamily
            };

            var root = new StackPanel { Margin = new Thickness(20) };

            root.Children.Add(new TextBlock
            {
                Text = "Ajuste Manual de Inventario",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#071821"))
            });

            root.Children.Add(new TextBlock
            {
                Text = $"{prod.Nombre} (SKU: {prod.CodigoBarras}) • Stock actual: {prod.StockTexto} {prod.UnidadMedida}",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C")),
                Margin = new Thickness(0, 3, 0, 14),
                TextWrapping = TextWrapping.Wrap
            });

            root.Children.Add(new TextBlock { Text = "Tipo de ajuste:", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            var cboTipo = new ComboBox { Height = 34, Margin = new Thickness(0, 0, 0, 10) };
            cboTipo.Items.Add("Establecer nuevo stock físico exacto");
            cboTipo.Items.Add("Sumar (+) o Restar (-) diferencia");
            cboTipo.SelectedIndex = 0;
            root.Children.Add(cboTipo);

            root.Children.Add(new TextBlock { Text = "Cantidad:", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            var txtCantidad = new TextBox
            {
                Height = 34,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 13,
                Text = prod.StockTexto,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(txtCantidad);

            cboTipo.SelectionChanged += (_, _) =>
            {
                txtCantidad.Text = cboTipo.SelectedIndex == 0 ? prod.StockTexto : "0";
                txtCantidad.Focus();
                txtCantidad.SelectAll();
            };

            root.Children.Add(new TextBlock { Text = "Motivo del ajuste (obligatorio):", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            var txtMotivo = new TextBox
            {
                Height = 34,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 16)
            };
            root.Children.Add(txtMotivo);

            var panelBotones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancelar = new Button { Content = "Cancelar", Width = 100, Height = 36, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            var btnConfirmar = new Button
            {
                Content = "Aplicar Ajuste",
                Width = 135,
                Height = 36,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#145A4C")),
                Cursor = Cursors.Hand
            };

            decimal resultadoStock = prod.StockActual;
            string resultadoMotivo = string.Empty;

            btnCancelar.Click += (_, _) => dlg.DialogResult = false;
            btnConfirmar.Click += (_, _) =>
            {
                if (!LeerDecimal(txtCantidad.Text, out decimal valor))
                {
                    MessageBox.Show("Ingresa una cantidad numérica válida.", "Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
                    txtCantidad.Focus();
                    return;
                }

                decimal calculado = cboTipo.SelectedIndex == 0 ? valor : prod.StockActual + valor;
                if (calculado < 0)
                {
                    MessageBox.Show("El stock resultante no puede ser negativo.", "Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!prod.EsGranel && calculado % 1 != 0)
                {
                    MessageBox.Show("Este producto se controla por piezas enteras.", "Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string m = txtMotivo.Text.Trim();
                if (string.IsNullOrWhiteSpace(m))
                {
                    MessageBox.Show("Debes especificar el motivo del ajuste de inventario.", "Motivo obligatorio", MessageBoxButton.OK, MessageBoxImage.Warning);
                    txtMotivo.Focus();
                    return;
                }

                resultadoStock = calculado;
                resultadoMotivo = m;
                dlg.DialogResult = true;
            };

            panelBotones.Children.Add(btnCancelar);
            panelBotones.Children.Add(btnConfirmar);
            root.Children.Add(panelBotones);

            dlg.Content = root;
            dlg.Loaded += (_, _) => { txtCantidad.Focus(); txtCantidad.SelectAll(); };

            bool ok = dlg.ShowDialog() == true;
            nuevoStock = resultadoStock;
            motivo = resultadoMotivo;
            return ok;
        }

        // =========================================================================
        // GUARDAR CAMBIOS, BAJA/ALTA Y EXPORTACIÓN
        // =========================================================================
        private void BtnGuardarCambios_Click(object sender, RoutedEventArgs e)
        {
            if (_productoSeleccionado == null)
            {
                MessageBox.Show("Selecciona un producto de la tabla para editar.",
                    "Catálogo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string nombre = TxtDetalleNombre.Text.Trim();
            if (string.IsNullOrWhiteSpace(nombre))
            {
                MessageBox.Show("El nombre del producto no puede quedar vacío.",
                    "Catálogo", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtDetalleNombre.Focus();
                return;
            }

            if (!LeerDecimal(TxtDetalleCosto.Text, out decimal costo) || costo < 0 ||
                !LeerDecimal(TxtDetallePrecio.Text, out decimal precio) || precio < 0 ||
                !LeerDecimal(TxtDetalleStockMin.Text, out decimal stockMin) || stockMin < 0)
            {
                MessageBox.Show("Revisa que costo, precio y stock mínimo sean valores numéricos válidos.",
                    "Catálogo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza modificar los datos o precios de '{_productoSeleccionado.Nombre}'."))
                return;

            bool esGranel = ChkDetalleGranel.IsChecked == true;
            bool controlaCad = ChkDetalleCaducidad.IsChecked == true;
            bool llevaEnvase = !esGranel && ChkDetalleEnvase.IsChecked == true;
            var envaseSel = llevaEnvase ? CboDetalleEnvase.SelectedItem as ItemEnvaseRetornable : null;
            bool nuevoEstadoActivo = ChkProductoActivo.IsChecked == true;

            _productoSeleccionado.Nombre = nombre;
            _productoSeleccionado.UnidadMedida = (CboDetalleUnidad.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "PZA";
            _productoSeleccionado.Categoria = CboDetalleCategoria.SelectedItem?.ToString() ?? "General / Abarrotes";
            _productoSeleccionado.Proveedor = CboDetalleProveedor.SelectedItem?.ToString() ?? "Sin proveedor";
            _productoSeleccionado.CostoPromedio = costo;
            _productoSeleccionado.PrecioVenta = precio;
            _productoSeleccionado.StockMinimo = stockMin;
            _productoSeleccionado.EsGranel = esGranel;
            _productoSeleccionado.ControlaCaducidad = controlaCad;
            _productoSeleccionado.FechaCaducidad = controlaCad ? DpDetalleCaducidad.SelectedDate : null;
            _productoSeleccionado.LlevaEnvase = envaseSel != null;
            _productoSeleccionado.EnvaseId = envaseSel?.Id;
            _productoSeleccionado.Activo = nuevoEstadoActivo;

            var resBd = _repoProductos.ActualizarProducto(_productoSeleccionado.Entidad);
            if (!resBd.Exitoso)
            {
                MessageBox.Show(resBd.Mensaje, "Error al guardar", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            SincronizacionPosService.CambiarEstadoProducto(_productoSeleccionado.Entidad.Id, nuevoEstadoActivo);
            _productoSeleccionado.NotificarCambios();
            BtnToggleEstado.Content = nuevoEstadoActivo ? "Dar de Baja" : "Dar de Alta";

            MessageBox.Show($"Cambios guardados en la base de datos para '{_productoSeleccionado.Nombre}'.",
                "Catálogo actualizado", MessageBoxButton.OK, MessageBoxImage.Information);

            GridCatalogo.Items.Refresh();
            AplicarFiltros();
        }

        private void BtnToggleEstado_Click(object sender, RoutedEventArgs e)
        {
            if (_productoSeleccionado == null)
            {
                MessageBox.Show("Selecciona un producto para dar de baja o alta.",
                    "Catálogo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool activar = !_productoSeleccionado.Activo;
            string accion = activar ? "dar de alta (activar)" : "dar de baja (desactivar)";

            if (!AutorizacionAdminService.SolicitarAutorizacion(this,
                    $"Autoriza {accion} el producto '{_productoSeleccionado.Nombre}'."))
                return;

            SincronizacionPosService.CambiarEstadoProducto(_productoSeleccionado.Entidad.Id, activar);

            _productoSeleccionado.Activo = activar;
            _productoSeleccionado.NotificarCambios();
            ChkProductoActivo.IsChecked = activar;
            BtnToggleEstado.Content = activar ? "Dar de Baja" : "Dar de Alta";

            GridCatalogo.Items.Refresh();
            AplicarFiltros();
        }

        private void BtnExportarCatalogo_Click(object sender, RoutedEventArgs e)
        {
            var lista = _todosLosProductos.ToList();

            if (lista.Count == 0)
            {
                MessageBox.Show("No hay productos en el inventario para exportar.",
                    "Exportar inventario", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var sfd = new SaveFileDialog
            {
                Title = "Exportar Inventario Actual",
                Filter = "Archivo CSV para Excel (*.csv)|*.csv|Libro de Excel (*.xls)|*.xls",
                FileName = $"Inventario_Actual_{DateTime.Now:yyyyMMdd_HHmm}.csv"
            };

            if (sfd.ShowDialog() != true) return;

            try
            {
                if (sfd.FileName.EndsWith(".xls", StringComparison.OrdinalIgnoreCase))
                {
                    ExportarInventarioExcelXml(lista, sfd.FileName);
                }
                else
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SKU,Nombre,Categoria,Proveedor,Unidad,StockActual,StockMinimo,CostoPromedio,PrecioVenta,Caducidad,EnvaseRetornable,Estado");

                    foreach (var p in lista)
                    {
                        string envase = p.LlevaEnvase
                            ? (CatalogoEnvasesService.ObtenerPorId(p.EnvaseId)?.NombreConPrecio ?? "Sí")
                            : "No";

                        sb.AppendLine(string.Join(",",
                            EscaparCsv(p.CodigoBarras),
                            EscaparCsv(p.Nombre),
                            EscaparCsv(p.Categoria),
                            EscaparCsv(p.Proveedor),
                            EscaparCsv(p.UnidadMedida),
                            p.StockActual.ToString(CultureInfo.InvariantCulture),
                            p.StockMinimo.ToString(CultureInfo.InvariantCulture),
                            p.CostoPromedio.ToString("0.00", CultureInfo.InvariantCulture),
                            p.PrecioVenta.ToString("0.00", CultureInfo.InvariantCulture),
                            EscaparCsv(p.CaducidadTexto),
                            EscaparCsv(envase),
                            EscaparCsv(p.EstadoTexto)));
                    }

                    File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                }
            }
            catch (IOException ex)
            {
                MessageBox.Show($"No se pudo exportar el archivo.\n\nDetalle: {ex.Message}",
                    "Error de exportación", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBox.Show($"Inventario completo exportado correctamente ({lista.Count} productos).\nUbicación: {sfd.FileName}",
                "Exportación exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static void ExportarInventarioExcelXml(List<ItemCatalogoProducto> lista, string ruta)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine("<?mso-application progid=\"Excel.Sheet\"?>");
            sb.AppendLine("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">");
            sb.AppendLine("<Worksheet ss:Name=\"Inventario\"><Table>");

            string[] headers = { "SKU", "Nombre", "Categoria", "Proveedor", "Unidad", "StockActual", "StockMinimo", "CostoPromedio", "PrecioVenta", "Caducidad", "Estado" };
            sb.Append("<Row>");
            foreach (var h in headers)
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(h)}</Data></Cell>");
            sb.AppendLine("</Row>");

            foreach (var p in lista)
            {
                sb.Append("<Row>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.CodigoBarras)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.Nombre)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.Categoria)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.Proveedor)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.UnidadMedida)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"Number\">{p.StockActual.ToString(CultureInfo.InvariantCulture)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"Number\">{p.StockMinimo.ToString(CultureInfo.InvariantCulture)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"Number\">{p.CostoPromedio.ToString("0.00", CultureInfo.InvariantCulture)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"Number\">{p.PrecioVenta.ToString("0.00", CultureInfo.InvariantCulture)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.CaducidadTexto)}</Data></Cell>");
                sb.Append($"<Cell><Data ss:Type=\"String\">{SecurityElement.Escape(p.EstadoTexto)}</Data></Cell>");
                sb.AppendLine("</Row>");
            }

            sb.AppendLine("</Table></Worksheet></Workbook>");
            File.WriteAllText(ruta, sb.ToString(), new UTF8Encoding(true));
        }

        private static string EscaparCsv(string? valor)
        {
            string texto = (valor ?? string.Empty).Replace("\"", "\"\"");
            return $"\"{texto}\"";
        }

        // =========================================================================
        // PESTAÑA 2: MERMAS SINCRONIZADAS CON VENTANA MERMAS + BOTÓN TICKET
        // =========================================================================
        private void RefrescarMermasCatalogo()
        {
            if (GridMermasCatalogo == null) return;

            var filas = new List<FilaMermaCatalogo>();
            var foliosGuardados = VentanaMermas.MermasHistorialStorage.CargarTodos();
            var foliosAgregados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var f in foliosGuardados.OrderByDescending(x => x.Fecha))
            {
                foliosAgregados.Add(f.Folio);
                foreach (var item in f.Items)
                {
                    filas.Add(new FilaMermaCatalogo
                    {
                        FolioMerma = f.Folio,
                        Codigo = item.Sku,
                        NombreProducto = item.NombreProducto,
                        Proveedor = item.Proveedor,
                        Cantidad = item.Cantidad,
                        CostoUnitario = item.CostoUnitario,
                        ImporteTotal = item.Subtotal,
                        Estado = f.EstadoCatalogo, // "Congelado por merma" | "Procesado" | "Pérdida"
                        Motivo = f.MotivoODictamenCompleto,
                        FechaTexto = f.EsProcesado && f.FechaProcesamiento.HasValue
                            ? f.FechaProcesamiento.Value.ToString("dd/MM/yyyy HH:mm")
                            : f.Fecha.ToString("dd/MM/yyyy HH:mm"),
                        FolioCompleto = f
                    });
                }
            }

            // Incluir mermas congeladas directas del servicio si aún no están en JSON
            foreach (var m in SincronizacionPosService.ObtenerProductosCongeladosMerma())
            {
                if (foliosAgregados.Contains(m.FolioMerma)) continue;

                filas.Add(new FilaMermaCatalogo
                {
                    FolioMerma = m.FolioMerma,
                    Codigo = m.Codigo,
                    NombreProducto = m.NombreProducto,
                    Proveedor = "Sin proveedor / Tienda",
                    Cantidad = m.Cantidad,
                    CostoUnitario = m.CostoUnitario,
                    ImporteTotal = m.ImporteTotal,
                    Estado = "Congelado por merma",
                    Motivo = m.Motivo,
                    FechaTexto = m.Fecha.ToString("dd/MM/yyyy HH:mm")
                });
            }

            int activasCount = filas.Count(x => x.Estado == "Congelado por merma");
            BtnTabMermas.Content = $"Mermas ({activasCount})";

            string q = (TxtBuscarMermaCatalogo?.Text ?? string.Empty).Trim();
            string estadoFiltro = (CboFiltroEstadoMermaCatalogo?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Todos los estados";

            var filtradas = filas.Where(m =>
            {
                bool okEstado = estadoFiltro == "Todos los estados" ||
                                string.Equals(m.Estado, estadoFiltro, StringComparison.OrdinalIgnoreCase);

                bool okTexto = string.IsNullOrWhiteSpace(q) ||
                               m.NombreProducto.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                               m.Codigo.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                               m.FolioMerma.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                               m.Proveedor.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                               m.Motivo.Contains(q, StringComparison.OrdinalIgnoreCase);

                return okEstado && okTexto;
            }).ToList();

            GridMermasCatalogo.ItemsSource = filtradas;

            decimal totalPiezas = filtradas.Sum(x => x.Cantidad);
            decimal totalImporte = filtradas.Sum(x => x.ImporteTotal);
            TxtResumenMermasCatalogo.Text =
                $"{activasCount} congeladas • {filas.Count} registros totales • {totalPiezas:0.##} unidades • Importe vista: {totalImporte:C2}";
        }

        private void CboFiltroEstadoMermaCatalogo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) RefrescarMermasCatalogo();
        }

        private void TxtBuscarMermaCatalogo_TextChanged(object sender, TextChangedEventArgs e) => RefrescarMermasCatalogo();
        private void BtnRefrescarMermas_Click(object sender, RoutedEventArgs e) => RefrescarMermasCatalogo();

        private void BtnVerTicketMermaCatalogo_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FilaMermaCatalogo fila }) return;

            var folio = fila.FolioCompleto
                        ?? VentanaMermas.MermasHistorialStorage.BuscarPorFolio(fila.FolioMerma)
                        ?? new VentanaMermas.FolioMerma
                        {
                            Folio = fila.FolioMerma,
                            Fecha = DateTime.Now,
                            EstadoCatalogo = fila.Estado,
                            Items = new List<VentanaMermas.LineaMerma>
                            {
                                new()
                                {
                                    Sku = fila.Codigo,
                                    NombreProducto = fila.NombreProducto,
                                    Proveedor = fila.Proveedor,
                                    Cantidad = fila.Cantidad,
                                    CostoUnitario = fila.CostoUnitario,
                                    Motivo = fila.Motivo
                                }
                            }
                        };

            TxtTicketCatalogoHeader.Text = $"Folio: {folio.Folio}  •  {folio.EstadoCatalogo.ToUpperInvariant()}";
            TxtContenidoTicketCatalogo.Text = VentanaMermas.MermasHistorialStorage.GenerarTextoTicketUnificado(folio);
            ModalTicketMermaCatalogo.Visibility = Visibility.Visible;
        }

        private void BtnImprimirTicketCatalogo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new PrintDialog();
            if (dlg.ShowDialog() == true)
            {
                var doc = new FlowDocument(new Paragraph(new Run(TxtContenidoTicketCatalogo.Text)))
                {
                    PagePadding = new Thickness(30),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11
                };
                dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, TxtTicketCatalogoHeader.Text);
            }
        }

        private void BtnGuardarTicketCatalogoPdf_Click(object sender, RoutedEventArgs e)
        {
            VentanaMermas.MermasHistorialStorage.ExportarTicketAPdf(TxtTicketCatalogoHeader.Text, TxtContenidoTicketCatalogo.Text);
        }

        private void BtnCopiarTicketCatalogo_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(TxtContenidoTicketCatalogo.Text);
            MessageBox.Show("Comprobante copiado al portapapeles.", "Ticket copiado", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnCerrarTicketCatalogo_Click(object sender, RoutedEventArgs e) => ModalTicketMermaCatalogo.Visibility = Visibility.Collapsed;

        // =========================================================================
        // PESTAÑA 3: CANCELADOS
        // =========================================================================
        private void RefrescarCanceladosCatalogo()
        {
            if (GridCanceladosCatalogo == null) return;

            var todos = SincronizacionPosService.ObtenerArticulosCompraCancelados();
            BtnTabCancelados.Content = $"Cancelados ({todos.Count})";

            if (_tabActiva != "Cancelados")
            {
                BtnTabCancelados.Style = (Style)FindResource(
                    todos.Count > 0 ? "BotonTabCanceladosAlerta" : "BotonTabInactivo");
            }

            string q = (TxtBuscarCanceladosCatalogo?.Text ?? string.Empty).Trim();
            var filtrados = string.IsNullOrWhiteSpace(q)
                ? todos
                : todos.Where(c =>
                    c.FolioTicket.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.ProveedorNombre.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.NombreProducto.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Codigo.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            GridCanceladosCatalogo.ItemsSource = filtrados;

            decimal totalUnidades = todos.Sum(x => x.CantidadRevertida);
            TxtResumenCanceladosCatalogo.Text =
                $"{todos.Count} artículos cancelados • {totalUnidades:0.##} unidades revertidas del stock";
        }

        private void TxtBuscarCanceladosCatalogo_TextChanged(object sender, TextChangedEventArgs e) => RefrescarCanceladosCatalogo();
        private void BtnRefrescarCancelados_Click(object sender, RoutedEventArgs e) => RefrescarCanceladosCatalogo();

        // =========================================================================
        // PESTAÑA 4: ENVASES Y CARTONES
        // =========================================================================
        private void RefrescarTablaEnvases()
        {
            if (GridEnvases == null) return;
            string q = (TxtBuscarEnvase?.Text ?? string.Empty).Trim();

            var todos = CatalogoEnvasesService.ObtenerTodos();
            var filtrados = string.IsNullOrWhiteSpace(q)
                ? todos
                : todos.Where(x =>
                    x.Nombre.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    x.Descripcion.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            GridEnvases.ItemsSource = filtrados;
            GridEnvases.Items.Refresh();

            int activos = todos.Count(x => x.Activo);
            TxtResumenEnvases.Text = $"{todos.Count} registrados • {activos} activos";
        }

        private void TxtBuscarEnvase_TextChanged(object sender, TextChangedEventArgs e) => RefrescarTablaEnvases();

        private void BtnGuardarEnvase_Click(object sender, RoutedEventArgs e)
        {
            string nombre = TxtEnvaseNombre.Text.Trim();
            if (string.IsNullOrWhiteSpace(nombre))
            {
                MessageBox.Show("El nombre del envase o cartón es obligatorio.", "Envases y Cartones", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtEnvaseNombre.Focus();
                return;
            }

            if (!LeerDecimal(TxtEnvasePrecio.Text, out decimal precio) || precio < 0)
            {
                MessageBox.Show("Ingresa un precio o importe de depósito válido.", "Envases y Cartones", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtEnvasePrecio.Focus();
                TxtEnvasePrecio.SelectAll();
                return;
            }

            string descripcion = TxtEnvaseDescripcion.Text.Trim();
            bool activo = ChkEnvaseActivo.IsChecked == true;

            if (_envaseEnEdicion == null)
            {
                CatalogoEnvasesService.Agregar(new ItemEnvaseRetornable
                {
                    Nombre = nombre,
                    Descripcion = descripcion,
                    PrecioDeposito = precio,
                    Activo = activo
                });
            }
            else
            {
                _envaseEnEdicion.Nombre = nombre;
                _envaseEnEdicion.Descripcion = descripcion;
                _envaseEnEdicion.PrecioDeposito = precio;
                _envaseEnEdicion.Activo = activo;
                CatalogoEnvasesService.NotificarActualizacion();
            }

            LimpiarFormularioEnvase();
            RefrescarTablaEnvases();
        }

        private void BtnEditarEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemEnvaseRetornable envase }) return;

            _envaseEnEdicion = envase;
            TxtTituloFormEnvase.Text = "Editar Envase o Cartón";
            BtnGuardarEnvase.Content = "Actualizar Envase";

            TxtEnvaseNombre.Text = envase.Nombre;
            TxtEnvaseDescripcion.Text = envase.Descripcion;
            TxtEnvasePrecio.Text = envase.PrecioDeposito.ToString("0.00", CultureInfo.InvariantCulture);
            ChkEnvaseActivo.IsChecked = envase.Activo;
            TxtEnvaseNombre.Focus();
        }

        private void BtnEliminarEnvaseFila_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ItemEnvaseRetornable envase }) return;

            var resp = MessageBox.Show($"¿Eliminar '{envase.Nombre}' del catálogo de envases?",
                "Confirmar eliminación", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (resp != MessageBoxResult.Yes) return;

            if (_envaseEnEdicion == envase)
                LimpiarFormularioEnvase();

            CatalogoEnvasesService.Eliminar(envase.Id);
            RefrescarTablaEnvases();
        }

        private void BtnLimpiarEnvase_Click(object sender, RoutedEventArgs e) => LimpiarFormularioEnvase();

        private void LimpiarFormularioEnvase()
        {
            _envaseEnEdicion = null;
            TxtTituloFormEnvase.Text = "Registrar Envase o Cartón";
            BtnGuardarEnvase.Content = "Guardar Envase";
            TxtEnvaseNombre.Clear();
            TxtEnvaseDescripcion.Clear();
            TxtEnvasePrecio.Text = "0.00";
            ChkEnvaseActivo.IsChecked = true;
        }

        // =========================================================================
        // UTILIDADES Y MODELOS
        // =========================================================================
        private static bool LeerDecimal(string? texto, out decimal valor)
        {
            string limpio = (texto ?? string.Empty).Trim().Replace("$", "").Replace(',', '.');
            return decimal.TryParse(limpio, NumberStyles.Any, CultureInfo.InvariantCulture, out valor);
        }

        private static void SeleccionarComboTexto(ComboBox combo, string texto)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                string? itemTexto = combo.Items[i] is ComboBoxItem cbi
                    ? cbi.Content?.ToString()
                    : combo.Items[i]?.ToString();

                if (string.Equals(itemTexto, texto, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void BtnCerrar_Click(object sender, RoutedEventArgs e) => Close();

        public sealed class FilaMermaCatalogo
        {
            public string FolioMerma { get; set; } = string.Empty;
            public string Codigo { get; set; } = string.Empty;
            public string NombreProducto { get; set; } = string.Empty;
            public string Proveedor { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            public decimal CostoUnitario { get; set; }
            public decimal ImporteTotal { get; set; }
            public string Estado { get; set; } = "Congelado por merma"; // "Congelado por merma" | "Procesado" | "Pérdida"
            public string Motivo { get; set; } = string.Empty;
            public string FechaTexto { get; set; } = string.Empty;
            public VentanaMermas.FolioMerma? FolioCompleto { get; set; }
        }

        public sealed class ItemCatalogoProducto : INotifyPropertyChanged
        {
            public Producto Entidad { get; set; }

            public ItemCatalogoProducto(Producto entidad)
            {
                Entidad = entidad;
                Categoria = LeerPropiedadOpcional<string>(entidad, "Categoria") ?? "General / Abarrotes";
                Proveedor = LeerPropiedadOpcional<string>(entidad, "Proveedor") ?? "Proveedor General";
                FechaCaducidad = LeerPropiedadOpcional<DateTime?>(entidad, "FechaCaducidad");
                EnvaseId = LeerPropiedadOpcional<int?>(entidad, "EnvaseRetornableId");
                LlevaEnvase = EnvaseId.HasValue;
            }

            public string CodigoBarras => Entidad.CodigoBarras;
            public string Nombre { get => Entidad.Nombre; set { Entidad.Nombre = value; OnPropertyChanged(); } }
            public string UnidadMedida { get => Entidad.UnidadMedida; set { Entidad.UnidadMedida = value; OnPropertyChanged(); } }
            public decimal StockActual { get => Entidad.StockActual; set { Entidad.StockActual = value; OnPropertyChanged(); OnPropertyChanged(nameof(StockTexto)); OnPropertyChanged(nameof(NivelStock)); } }
            public decimal StockMinimo { get => Entidad.StockMinimo; set { Entidad.StockMinimo = value; OnPropertyChanged(); OnPropertyChanged(nameof(StockMinimoTexto)); OnPropertyChanged(nameof(NivelStock)); } }
            public decimal CostoPromedio { get => Entidad.CostoPromedio; set { Entidad.CostoPromedio = value; OnPropertyChanged(); } }
            public decimal PrecioVenta { get => Entidad.PrecioVenta; set { Entidad.PrecioVenta = value; OnPropertyChanged(); } }
            public bool EsGranel { get => Entidad.EsGranel; set { Entidad.EsGranel = value; OnPropertyChanged(); } }
            public bool ControlaCaducidad { get => Entidad.ControlaCaducidad; set { Entidad.ControlaCaducidad = value; OnPropertyChanged(); OnPropertyChanged(nameof(CaducidadTexto)); OnPropertyChanged(nameof(NivelCaducidad)); } }
            public bool Activo { get => Entidad.Activo; set { Entidad.Activo = value; OnPropertyChanged(); OnPropertyChanged(nameof(EstadoTexto)); } }

            private string _categoria = "General / Abarrotes";
            public string Categoria { get => _categoria; set { _categoria = value; EscribirPropiedadOpcional(Entidad, "Categoria", value); OnPropertyChanged(); } }

            private string _proveedor = "Proveedor General";
            public string Proveedor { get => _proveedor; set { _proveedor = value; EscribirPropiedadOpcional(Entidad, "Proveedor", value); OnPropertyChanged(); } }

            private DateTime? _fechaCaducidad;
            public DateTime? FechaCaducidad { get => _fechaCaducidad; set { _fechaCaducidad = value; EscribirPropiedadOpcional(Entidad, "FechaCaducidad", value); OnPropertyChanged(); OnPropertyChanged(nameof(CaducidadTexto)); OnPropertyChanged(nameof(NivelCaducidad)); } }

            public bool LlevaEnvase { get; set; }

            private int? _envaseId;
            public int? EnvaseId { get => _envaseId; set { _envaseId = value; EscribirPropiedadOpcional(Entidad, "EnvaseRetornableId", value); OnPropertyChanged(); } }

            public string StockTexto => EsGranel ? StockActual.ToString("0.###", CultureInfo.InvariantCulture) : StockActual.ToString("0.##", CultureInfo.InvariantCulture);
            public string StockMinimoTexto => EsGranel ? StockMinimo.ToString("0.###", CultureInfo.InvariantCulture) : StockMinimo.ToString("0.##", CultureInfo.InvariantCulture);

            public string NivelStock
            {
                get
                {
                    if (StockActual <= 0) return "Agotado";
                    if (StockActual <= StockMinimo) return "Bajo";
                    return "Normal";
                }
            }

            public string NivelCaducidad
            {
                get
                {
                    if (!ControlaCaducidad) return "SinControl";
                    if (!FechaCaducidad.HasValue) return "Normal";
                    if (FechaCaducidad.Value.Date < DateTime.Today) return "Vencida";
                    if (FechaCaducidad.Value.Date <= DateTime.Today.AddDays(15)) return "Proxima";
                    return "Normal";
                }
            }

            public string CaducidadTexto
            {
                get
                {
                    if (!ControlaCaducidad) return "No aplica";
                    if (!FechaCaducidad.HasValue) return "Por lote";
                    int dias = (FechaCaducidad.Value.Date - DateTime.Today).Days;
                    if (dias < 0) return $"Venc. {FechaCaducidad.Value:dd/MM/yy}";
                    if (dias <= 15) return $"{FechaCaducidad.Value:dd/MM/yy} ({dias}d)";
                    return FechaCaducidad.Value.ToString("dd/MM/yyyy");
                }
            }

            public string EstadoTexto => Activo ? "Activo" : "Inactivo";

            public void NotificarCambios() => OnPropertyChanged(string.Empty);

            private static T? LeerPropiedadOpcional<T>(object obj, string propName)
            {
                var prop = obj.GetType().GetProperty(propName);
                if (prop == null) return default;
                var val = prop.GetValue(obj);
                return val is T typed ? typed : default;
            }

            private static void EscribirPropiedadOpcional(object obj, string propName, object? valor)
            {
                var prop = obj.GetType().GetProperty(propName);
                if (prop != null && prop.CanWrite)
                    prop.SetValue(obj, valor);
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }
    }
}

namespace MiPOS.Servicios
{
    public sealed class ItemEnvaseRetornable
    {
        public int Id { get; set; }
        public string Nombre { get; set; } = string.Empty;
        public string Descripcion { get; set; } = string.Empty;
        public decimal PrecioDeposito { get; set; }
        public bool Activo { get; set; } = true;

        public string NombreConPrecio => $"{Nombre} ({PrecioDeposito:C2})";
        public string EstadoTexto => Activo ? "Activo" : "Inactivo";
    }

    public static class CatalogoEnvasesService
    {
        private static int _siguienteId = 5;
        private static readonly List<ItemEnvaseRetornable> _envases = new()
        {
            new ItemEnvaseRetornable { Id = 1, Nombre = "Envase Vidrio 1.25L", Descripcion = "Botella de vidrio retornable refresco familiar", PrecioDeposito = 10.00m, Activo = true },
            new ItemEnvaseRetornable { Id = 2, Nombre = "Cartón Cerveza 24 pzas", Descripcion = "Cartón / reja retornable para 24 botellas de 355ml", PrecioDeposito = 45.00m, Activo = true },
            new ItemEnvaseRetornable { Id = 3, Nombre = "Garrafón 20L", Descripcion = "Garrafón de policarbonato retornable para agua purificada", PrecioDeposito = 85.00m, Activo = true },
            new ItemEnvaseRetornable { Id = 4, Nombre = "Envase Vidrio 355ml", Descripcion = "Botella individual de vidrio retornable", PrecioDeposito = 5.00m, Activo = true }
        };

        public static event Action? EnvasesActualizados;

        public static List<ItemEnvaseRetornable> ObtenerTodos() => _envases.ToList();

        public static List<ItemEnvaseRetornable> ObtenerActivos() =>
            _envases.Where(e => e.Activo).ToList();

        public static ItemEnvaseRetornable? ObtenerPorId(int? id) =>
            id.HasValue ? _envases.FirstOrDefault(e => e.Id == id.Value) : null;

        public static void Agregar(ItemEnvaseRetornable envase)
        {
            envase.Id = _siguienteId++;
            _envases.Add(envase);
            NotificarActualizacion();
        }

        public static void Eliminar(int id)
        {
            var existente = _envases.FirstOrDefault(e => e.Id == id);
            if (existente != null)
            {
                _envases.Remove(existente);
                NotificarActualizacion();
            }
        }

        public static void NotificarActualizacion() => EnvasesActualizados?.Invoke();
    }
}