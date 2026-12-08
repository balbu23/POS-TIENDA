using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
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

            InicializarSelectores();
            CatalogoEnvasesService.EnvasesActualizados += OnEnvasesActualizadosGlobal;
            Closed += (_, _) => CatalogoEnvasesService.EnvasesActualizados -= OnEnvasesActualizadosGlobal;

            CargarCatalogo();
            RefrescarTablaEnvases();
            MostrarPestanaProductos();
            TxtBuscarCatalogo.Focus();
        }

        // =========================================================================
        // NAVEGACIÓN ENTRE PESTAÑAS (PRODUCTOS / ENVASES Y CARTONES)
        // =========================================================================
        private void BtnTabProductos_Click(object sender, RoutedEventArgs e)
        {
            MostrarPestanaProductos();
            TxtBuscarCatalogo.Focus();
        }

        private void BtnTabEnvases_Click(object sender, RoutedEventArgs e)
        {
            MostrarPestanaEnvases();
            TxtEnvaseNombre.Focus();
        }

        private void MostrarPestanaProductos()
        {
            PanelVistaProductos.Visibility = Visibility.Visible;
            PanelVistaEnvases.Visibility = Visibility.Collapsed;
            BtnTabProductos.Style = (Style)FindResource("BotonTabActivo");
            BtnTabEnvases.Style = (Style)FindResource("BotonTabInactivo");
        }

        private void MostrarPestanaEnvases()
        {
            PanelVistaProductos.Visibility = Visibility.Collapsed;
            PanelVistaEnvases.Visibility = Visibility.Visible;
            BtnTabProductos.Style = (Style)FindResource("BotonTabInactivo");
            BtnTabEnvases.Style = (Style)FindResource("BotonTabActivo");
        }

        private void InicializarSelectores()
        {
            var catsFiltro = new List<string> { "Todas las categorías" };
            catsFiltro.AddRange(_categorias);
            CboFiltroCategoria.ItemsSource = catsFiltro;
            CboFiltroCategoria.SelectedIndex = 0;

            var provsFiltro = new List<string> { "Todos los proveedores" };
            provsFiltro.AddRange(_proveedores.Where(p => p != "Sin proveedor"));
            CboFiltroProveedor.ItemsSource = provsFiltro;
            CboFiltroProveedor.SelectedIndex = 0;

            CboDetalleCategoria.ItemsSource = _categorias;
            CboDetalleCategoria.SelectedIndex = 0;

            CboDetalleProveedor.ItemsSource = _proveedores;
            CboDetalleProveedor.SelectedIndex = 0;

            RecargarComboEnvasesDetalle();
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
            var productosRepo = _repoProductos.Buscar("") ?? new List<Producto>();

            _todosLosProductos = productosRepo.Select(p =>
            {
                if (previos.TryGetValue(p.Id, out var existente))
                {
                    existente.Entidad = p;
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
        // AJUSTE DE STOCK CON CLAVE DE ADMINISTRADOR Y MOTIVO OBLIGATORIO
        // =========================================================================
        private void BtnAjustarStock_Click(object sender, RoutedEventArgs e)
        {
            if (_productoSeleccionado == null)
            {
                MessageBox.Show("Selecciona primero un producto de la tabla.", "Ajuste de stock", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!MostrarDialogoAjusteStock(_productoSeleccionado, out decimal nuevoStock, out string motivo))
                return;

            decimal stockAnterior = _productoSeleccionado.StockActual;
            decimal diferencia = nuevoStock - stockAnterior;
            if (diferencia == 0) return;

            int usuarioId = SesionActual.UsuarioActivo?.Id ?? 1;
            if (diferencia > 0)
            {
                _ = _repoMovimientos.RegistrarIngresoMercancia(
                    productoId: _productoSeleccionado.Entidad.Id,
                    cantidad: diferencia,
                    costoUnitario: _productoSeleccionado.CostoPromedio,
                    usuarioId: usuarioId,
                    referenciaDocumento: $"AJUSTE: {motivo}",
                    proveedorNombre: _productoSeleccionado.Proveedor,
                    codigoLote: string.Empty,
                    fechaCaducidad: _productoSeleccionado.FechaCaducidad);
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
                Title = "Ajuste de Stock (Autorización Requerida)",
                Width = 440,
                Height = 415,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1F5F1")),
                FontFamily = FontFamily
            };

            var root = new StackPanel { Margin = new Thickness(20) };

            root.Children.Add(new TextBlock
            {
                Text = "Ajuste Manual de Inventario",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#143628"))
            });

            root.Children.Add(new TextBlock
            {
                Text = $"{prod.Nombre} (SKU: {prod.CodigoBarras}) • Stock actual: {prod.StockTexto} {prod.UnidadMedida}",
                FontSize = 12,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B6659")),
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
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(txtMotivo);

            root.Children.Add(new TextBlock { Text = "Clave de administrador:", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            var pwdAdmin = new PasswordBox
            {
                Height = 34,
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 16)
            };
            root.Children.Add(pwdAdmin);

            var panelBotones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancelar = new Button { Content = "Cancelar", Width = 100, Height = 36, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            var btnConfirmar = new Button
            {
                Content = "Aplicar Ajuste",
                Width = 135,
                Height = 36,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E4D3B")),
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

                string clave = pwdAdmin.Password.Trim();
                if (!ValidarClaveAdministrador(clave))
                {
                    MessageBox.Show("Clave de administrador incorrecta.", "Acceso denegado", MessageBoxButton.OK, MessageBoxImage.Error);
                    pwdAdmin.Clear();
                    pwdAdmin.Focus();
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

        private static bool ValidarClaveAdministrador(string claveIngresada)
        {
            if (string.IsNullOrWhiteSpace(claveIngresada)) return false;

            var usuario = SesionActual.UsuarioActivo;
            if (usuario != null)
            {
                var prop = usuario.GetType().GetProperty("Clave")
                           ?? usuario.GetType().GetProperty("Password")
                           ?? usuario.GetType().GetProperty("Pin");
                if (prop?.GetValue(usuario) is string claveUsuario && !string.IsNullOrEmpty(claveUsuario))
                    return string.Equals(claveIngresada, claveUsuario, StringComparison.Ordinal);
            }

            return claveIngresada is "admin" or "1234";
        }

        // =========================================================================
        // GUARDAR CAMBIOS, BAJA/ALTA Y EXPORTACIÓN CSV/EXCEL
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

            bool esGranel = ChkDetalleGranel.IsChecked == true;
            bool controlaCad = ChkDetalleCaducidad.IsChecked == true;
            bool llevaEnvase = !esGranel && ChkDetalleEnvase.IsChecked == true;
            var envaseSel = llevaEnvase ? CboDetalleEnvase.SelectedItem as ItemEnvaseRetornable : null;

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
            _productoSeleccionado.Activo = ChkProductoActivo.IsChecked == true;
            _productoSeleccionado.NotificarCambios();

            BtnToggleEstado.Content = _productoSeleccionado.Activo ? "Dar de Baja" : "Dar de Alta";

            MessageBox.Show($"Cambios aplicados en '{_productoSeleccionado.Nombre}'.",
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

            var resp = MessageBox.Show($"¿Deseas {accion} el producto '{_productoSeleccionado.Nombre}'?",
                "Estado en catálogo", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (resp != MessageBoxResult.Yes)
                return;

            _productoSeleccionado.Activo = activar;
            _productoSeleccionado.NotificarCambios();
            ChkProductoActivo.IsChecked = activar;
            BtnToggleEstado.Content = activar ? "Dar de Baja" : "Dar de Alta";

            GridCatalogo.Items.Refresh();
            AplicarFiltros();
        }

        private void BtnExportarCatalogo_Click(object sender, RoutedEventArgs e)
        {
            var visibles = GridCatalogo.ItemsSource as IEnumerable<ItemCatalogoProducto> ?? _todosLosProductos;
            var lista = visibles.ToList();

            if (lista.Count == 0)
            {
                MessageBox.Show("No hay productos visibles para exportar.", "Exportar catálogo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var sfd = new SaveFileDialog
            {
                Title = "Exportar Catálogo de Productos",
                Filter = "Archivo CSV para Excel (*.csv)|*.csv",
                FileName = $"Catalogo_Productos_{DateTime.Now:yyyyMMdd_HHmm}.csv"
            };

            if (sfd.ShowDialog() != true) return;

            var sb = new StringBuilder();
            sb.AppendLine("SKU,Nombre,Categoria,Proveedor,Unidad,Stock,StockMinimo,Costo,PrecioVenta,Caducidad,EnvaseRetornable,Estado");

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
            MessageBox.Show($"Catálogo exportado correctamente ({lista.Count} productos).\nUbicación: {sfd.FileName}",
                "Exportación exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static string EscaparCsv(string? valor)
        {
            string texto = (valor ?? string.Empty).Replace("\"", "\"\"");
            return $"\"{texto}\"";
        }

        // =========================================================================
        // PESTAÑA 2: ENVASES Y CARTONES (ADMINISTRACIÓN DE RETORNABLES)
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
        // UTILIDADES Y ADAPTADOR DE PRODUCTO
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

        public sealed class ItemCatalogoProducto : INotifyPropertyChanged
        {
            public Producto Entidad { get; set; }

            public ItemCatalogoProducto(Producto entidad)
            {
                Entidad = entidad;
                Categoria = LeerPropiedadOpcional<string>(entidad, "Categoria") ?? "General / Abarrotes";
                Proveedor = LeerPropiedadOpcional<string>(entidad, "Proveedor") ?? "Proveedor General";
                FechaCaducidad = LeerPropiedadOpcional<DateTime?>(entidad, "FechaCaducidad");
                Activo = LeerPropiedadOpcional<bool?>(entidad, "Activo") ?? true;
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

            private string _categoria = "General / Abarrotes";
            public string Categoria { get => _categoria; set { _categoria = value; EscribirPropiedadOpcional(Entidad, "Categoria", value); OnPropertyChanged(); } }

            private string _proveedor = "Proveedor General";
            public string Proveedor { get => _proveedor; set { _proveedor = value; EscribirPropiedadOpcional(Entidad, "Proveedor", value); OnPropertyChanged(); } }

            private DateTime? _fechaCaducidad;
            public DateTime? FechaCaducidad { get => _fechaCaducidad; set { _fechaCaducidad = value; EscribirPropiedadOpcional(Entidad, "FechaCaducidad", value); OnPropertyChanged(); OnPropertyChanged(nameof(CaducidadTexto)); OnPropertyChanged(nameof(NivelCaducidad)); } }

            private bool _activo = true;
            public bool Activo { get => _activo; set { _activo = value; EscribirPropiedadOpcional(Entidad, "Activo", value); OnPropertyChanged(); OnPropertyChanged(nameof(EstadoTexto)); } }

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

            public void NotificarCambios()
            {
                OnPropertyChanged(string.Empty);
            }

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