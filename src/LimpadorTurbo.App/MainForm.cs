using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LimpadorTurbo;
namespace LimpadorTurbo.App;
public sealed class MainForm : Form
{
    // Tema
    private static readonly Color BackgroundColor = Color.FromArgb(11, 15, 20);
    private static readonly Color SurfaceColor = Color.FromArgb(17, 24, 33);
    private static readonly Color CardColor = Color.FromArgb(21, 30, 41);
    private static readonly Color BorderColor = Color.FromArgb(39, 52, 67);
    private static readonly Color TextColor = Color.FromArgb(232, 239, 246);
    private static readonly Color MutedColor = Color.FromArgb(139, 153, 168);
    private static readonly Color AccentColor = Color.FromArgb(55, 207, 157);
    private static readonly Color AccentHoverColor = Color.FromArgb(74, 224, 174);
    private static readonly Color AccentDarkColor = Color.FromArgb(25, 62, 54);
    private static readonly Color BlueColor = Color.FromArgb(82, 157, 242);
    private static readonly Color WarningColor = Color.FromArgb(231, 184, 99);
    private static readonly Color DangerColor = Color.FromArgb(235, 111, 125);
    private readonly List<Font> _ownedFonts = new();
    private readonly string _fontName;
    // Núcleo
    private readonly IReadOnlyList<TargetRoot> _roots;
    private readonly PathGuard _guard;
    private readonly Scanner _scanner;
    private readonly DeletionManifest? _manifest;
    private readonly Restorer? _restorer;
    private readonly string? _manifestError;
    private readonly bool _runningAsAdmin;
    // Estado
    private ScanResult? _lastScan;
    private CancellationTokenSource? _scanCts;
    private bool _busy;
    private bool _scanning;
    private bool _initializing;
    private bool _restoreLoaded;
    private bool _disposed;
    // Navegação
    private readonly Button _cleanNavButton = new();
    private readonly Button _restoreNavButton = new();
    private readonly Panel _pageHost = new();
    private Panel _cleanPage = null!;
    private Panel _restorePage = null!;
    // Cabeçalho
    private readonly Label _headerCountLabel = new();
    private readonly Label _headerBytesLabel = new();
    // Limpeza
    private readonly ComboBox _unitCombo = new();
    private readonly CheckBox _tempCheck = new();
    private readonly CheckBox _crashCheck = new();
    private readonly ComboBox _ageCombo = new();
    private readonly Button _analyzeButton = new();
    private readonly Button _cancelButton = new();
    private readonly Button _applyButton = new();
    private readonly Label _safeNote = new();
    private Label _tempCountLabel = new();
    private Label _tempBytesLabel = new();
    private Label _crashCountLabel = new();
    private Label _crashBytesLabel = new();
    private readonly Label _selectionSummaryLabel = new();
    private readonly DataGridView _cleanGrid = new();
    private readonly Label _cleanEmptyLabel = new();
    // Restauração
    private readonly Button _restoreRefreshButton = new();
    private readonly Button _restoreButton = new();
    private readonly DataGridView _restoreGrid = new();
    private readonly Label _restoreEmptyLabel = new();
    // Rodapé
    private readonly Label _statusLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _logsButton = new();
    private string SelectedUnit => (_unitCombo.SelectedItem as DriveChoice)?.Root ?? string.Empty;
    private ScanTargetSelection SelectedTargets
    {
        get
        {
            ScanTargetSelection result = ScanTargetSelection.None;
            if (_tempCheck.Checked) result |= ScanTargetSelection.Temp;
            if (_crashCheck.Checked) result |= ScanTargetSelection.CrashDumps;
            return result;
        }
    }
    // Construção
    public MainForm()
    {
        _fontName = ResolveFontName();
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Text = "LimpadorTurbo";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = true;
        MaximizeBox = true;
        BackColor = BackgroundColor;
        ForeColor = TextColor;
        Font = CreateFont(9.5f);
        ClientSize = new Size(1180, 760);
        MinimumSize = new Size(940, 650);
        _roots = Targets.GetDefaultRoots();
        _guard = new PathGuard(_roots);
        _scanner = new Scanner(_guard);
        try
        {
            _manifest = DeletionManifest.CreateDefault();
            _restorer = new Restorer(_manifest, _guard, new WindowsRecycleCatalog());
        }
        catch (Exception ex) { _manifestError = ex.Message; }
        try { _runningAsAdmin = Deleter.IsRunningAsAdmin(); }
        catch
        {
            // Falha ao verificar privilégio = execução não confiável.
            _runningAsAdmin = true;
        }
        InitializeControls();
        ConfigureCleanGrid();
        ConfigureRestoreGrid();
        _initializing = true;
        _tempCheck.Checked = true;
        _crashCheck.Checked = true;
        _ageCombo.Items.AddRange(new object[] { "7 dias", "14 dias", "30 dias" });
        _ageCombo.SelectedIndex = 0;
        PopulateDrives();
        _initializing = false;
        BuildInterface();
        WireEvents();
        ClearPreview("Escolha uma unidade e clique em Analisar.");
        UpdateAvailability();
        _statusLabel.Text = "Pronto. A análise não modifica seus arquivos.";
    }
    // Inicialização dos controles
    private void InitializeControls()
    {
        ConfigureCombo(_unitCombo);
        ConfigureCombo(_ageCombo);
        ConfigureCheckBox(_tempCheck, "Temp");
        ConfigureCheckBox(_crashCheck, "CrashDumps");
        _analyzeButton.Text = "Analisar";
        ConfigureButton(_analyzeButton, primary: true);
        _cancelButton.Text = "Cancelar";
        ConfigureButton(_cancelButton);
        _cancelButton.BackColor = SurfaceColor;
        _cancelButton.ForeColor = WarningColor;
        _cancelButton.Visible = false;
        _applyButton.Text = "Enviar pra Lixeira";
        ConfigureButton(_applyButton, primary: true);
        _applyButton.Size = new Size(225, 46);
        _applyButton.Enabled = false;
        _restoreRefreshButton.Text = "Atualizar histórico";
        ConfigureButton(_restoreRefreshButton);
        _restoreButton.Text = "Restaurar selecionados";
        ConfigureButton(_restoreButton, primary: true);
        _restoreButton.Size = new Size(210, 42);
        _restoreButton.Enabled = false;
        _logsButton.Text = "Abrir logs";
        ConfigureButton(_logsButton);
        _logsButton.Size = new Size(105, 34);
        _safeNote.AutoSize = false;
        _safeNote.Dock = DockStyle.Fill;
        _safeNote.ForeColor = MutedColor;
        _safeNote.TextAlign = ContentAlignment.MiddleLeft;
        _safeNote.Font = CreateFont(8.5f);
        _selectionSummaryLabel.AutoSize = true;
        _selectionSummaryLabel.ForeColor = MutedColor;
        _selectionSummaryLabel.Text = "0 selecionados";
        _headerCountLabel.AutoSize = true;
        _headerCountLabel.Text = "0 arquivos";
        _headerCountLabel.Font = CreateFont(21, FontStyle.Bold);
        _headerCountLabel.ForeColor = TextColor;
        _headerBytesLabel.AutoSize = true;
        _headerBytesLabel.Text = "Nenhuma análise realizada";
        _headerBytesLabel.Font = CreateFont(8.5f);
        _headerBytesLabel.ForeColor = MutedColor;
        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.ForeColor = MutedColor;
        _statusLabel.Font = CreateFont(8.5f);
        _statusLabel.AutoEllipsis = true;
        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Style = ProgressBarStyle.Blocks;
        _progressBar.Visible = false;
        _progressBar.MarqueeAnimationSpeed = 30;
        ConfigureEmptyLabel(_cleanEmptyLabel, "Sua prévia aparecerá aqui.\n\n" + "Os arquivos só serão enviados para a Lixeira após sua confirmação.");
        ConfigureEmptyLabel(_restoreEmptyLabel, "Nenhum item no histórico de restauração.\n\n" + "Arquivos enviados para a Lixeira pelo LimpadorTurbo aparecerão aqui.");
        ConfigureNavButton(_cleanNavButton);
        ConfigureNavButton(_restoreNavButton);
    }
    private void ConfigureCombo(ComboBox combo)
    {
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.FlatStyle = FlatStyle.Flat;
        combo.BackColor = SurfaceColor;
        combo.ForeColor = TextColor;
        combo.Font = CreateFont(9f);
        combo.IntegralHeight = false;
        combo.MaxDropDownItems = 10;
    }
    private void ConfigureCheckBox(CheckBox checkBox, string text)
    {
        checkBox.Text = text;
        checkBox.AutoSize = true;
        checkBox.ForeColor = TextColor;
        checkBox.BackColor = Color.Transparent;
        checkBox.Font = CreateFont(9f);
        checkBox.FlatStyle = FlatStyle.Flat;
        checkBox.Margin = new Padding(0, 7, 18, 0);
        checkBox.Cursor = Cursors.Hand;
    }
    private void ConfigureButton(Button button, bool primary = false)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = BorderColor;
        button.FlatAppearance.MouseOverBackColor = primary ? AccentHoverColor : CardColor;
        button.FlatAppearance.MouseDownBackColor = primary ? AccentColor : SurfaceColor;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? AccentColor : SurfaceColor;
        button.ForeColor = primary ? BackgroundColor : TextColor;
        button.Font = CreateFont(9f, primary ? FontStyle.Bold : FontStyle.Regular);
        button.Cursor = Cursors.Hand;
        button.Height = 38;
        button.AutoSize = false;
    }
    private void ConfigureNavButton(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.UseVisualStyleBackColor = false;
        button.Size = new Size(132, 40);
        button.Font = CreateFont(9.5f, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        button.TextAlign = ContentAlignment.MiddleCenter;
    }
    private void ConfigureEmptyLabel(Label label, string text)
    {
        label.Dock = DockStyle.Fill;
        label.BackColor = SurfaceColor;
        label.ForeColor = MutedColor;
        label.Font = CreateFont(10f);
        label.Text = text;
        label.TextAlign = ContentAlignment.MiddleCenter;
        label.Visible = true;
    }
    // Construção da janela
    private void BuildInterface()
    {
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = BackgroundColor, ColumnCount = 1, RowCount = 4, Padding = new Padding(26, 18, 26, 14), Margin = Padding.Empty };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 106));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        _cleanPage = BuildCleanPage();
        _restorePage = BuildRestorePage();
        _pageHost.Dock = DockStyle.Fill;
        _pageHost.BackColor = BackgroundColor;
        _cleanPage.Visible = true;
        _restorePage.Visible = false;
        _pageHost.Controls.Add(_restorePage);
        _pageHost.Controls.Add(_cleanPage);
        shell.Controls.Add(BuildHeader(), 0, 0);
        shell.Controls.Add(BuildNavigation(), 0, 1);
        shell.Controls.Add(_pageHost, 0, 2);
        shell.Controls.Add(BuildFooter(), 0, 3);
        Controls.Add(shell);
    }
    private Control BuildHeader()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = BackgroundColor, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        var brand = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = BackgroundColor, Padding = new Padding(0, 15, 0, 8), Margin = Padding.Empty };
        var logo = new Panel { Size = new Size(54, 54), BackColor = AccentDarkColor, Margin = new Padding(0, 4, 14, 0) };
        var logoText = MakeLabel("LT", 18, AccentColor, FontStyle.Bold);
        logoText.Dock = DockStyle.Fill;
        logoText.TextAlign = ContentAlignment.MiddleCenter;
        logo.Controls.Add(logoText);
        var brandText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = BackgroundColor, Margin = Padding.Empty, Padding = Padding.Empty };
        brandText.Controls.Add(MakeLabel("LIMPADOR DE ARQUIVOS SEGURO", 8, AccentColor, FontStyle.Bold));
        brandText.Controls.Add(MakeLabel("LimpadorTurbo", 25, TextColor, FontStyle.Bold));
        brandText.Controls.Add(MakeLabel("Limpeza controlada. Restauração pelo histórico do aplicativo.", 8.5f, MutedColor));
        brand.Controls.Add(logo);
        brand.Controls.Add(brandText);
        Panel summaryCard = CreateCard();
        summaryCard.Dock = DockStyle.Fill;
        summaryCard.Margin = new Padding(12, 8, 0, 8);
        summaryCard.Padding = new Padding(14, 10, 14, 10);
        var summaryLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = Padding.Empty, Margin = Padding.Empty };
        summaryLayout.Controls.Add(MakeLabel("ARQUIVOS ELEGÍVEIS", 8, MutedColor, FontStyle.Bold));
        summaryLayout.Controls.Add(_headerCountLabel);
        summaryLayout.Controls.Add(_headerBytesLabel);
        summaryCard.Controls.Add(summaryLayout);
        layout.Controls.Add(brand, 0, 0);
        layout.Controls.Add(summaryCard, 1, 0);
        return layout;
    }
    private Control BuildNavigation()
    {
        var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = BackgroundColor, Padding = new Padding(0, 7, 0, 5), Margin = Padding.Empty };
        _cleanNavButton.Text = "Limpar";
        _restoreNavButton.Text = "Restaurar";
        UpdateNavigationStyles(false);
        nav.Controls.Add(_cleanNavButton);
        nav.Controls.Add(_restoreNavButton);
        return nav;
    }
    private Control BuildFooter()
    {
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = BackgroundColor, Margin = Padding.Empty, Padding = new Padding(0, 3, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        footer.Controls.Add(_statusLabel, 0, 0);
        footer.Controls.Add(_progressBar, 1, 0);
        footer.Controls.Add(_logsButton, 2, 0);
        return footer;
    }
    // Página Limpar
    private Panel BuildCleanPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = BackgroundColor, Padding = new Padding(0, 8, 0, 0), Margin = Padding.Empty };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 105));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
        page.Controls.Add(BuildOptionsCard(), 0, 0);
        page.Controls.Add(BuildTargetCards(), 0, 1);
        page.Controls.Add(BuildCleanGridCard(), 0, 2);
        page.Controls.Add(BuildCleanActions(), 0, 3);
        return page;
    }
    private Control BuildOptionsCard()
    {
        Panel card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(14, 7, 14, 5);
        card.Margin = new Padding(0, 0, 0, 8);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.Transparent, Margin = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = Padding.Empty, Margin = Padding.Empty, BackColor = Color.Transparent };
        _unitCombo.Width = 245; _unitCombo.Height = 34;
        _ageCombo.Width = 118; _ageCombo.Height = 34;
        fields.Controls.Add(BuildField("UNIDADE", _unitCombo, 265));
        var targetField = new Panel { Width = 310, Height = 62, Margin = new Padding(4, 0, 15, 0) };
        var targetCaption = MakeLabel("ALVOS PERMITIDOS", 8, MutedColor, FontStyle.Bold);
        targetCaption.Location = new Point(0, 0);
        var targetChecks = new FlowLayoutPanel { Location = new Point(0, 24), Size = new Size(305, 34), WrapContents = false, FlowDirection = FlowDirection.LeftToRight, BackColor = Color.Transparent, Margin = Padding.Empty, Padding = Padding.Empty };
        targetChecks.Controls.Add(_tempCheck);
        targetChecks.Controls.Add(_crashCheck);
        targetField.Controls.Add(targetCaption);
        targetField.Controls.Add(targetChecks);
        fields.Controls.Add(targetField);
        fields.Controls.Add(BuildField("IDADE MÍNIMA", _ageCombo, 135));
        var actions = new Panel { Width = 235, Height = 62, Margin = new Padding(4, 0, 0, 0) };
        var actionCaption = MakeLabel("VERIFICAÇÃO", 8, MutedColor, FontStyle.Bold);
        actionCaption.Location = new Point(0, 0);
        _analyzeButton.Size = new Size(126, 36);
        _cancelButton.Size = new Size(94, 36);
        _analyzeButton.Location = new Point(0, 24);
        _cancelButton.Location = new Point(133, 24);
        actions.Controls.Add(actionCaption);
        actions.Controls.Add(_analyzeButton);
        actions.Controls.Add(_cancelButton);
        fields.Controls.Add(actions);
        layout.Controls.Add(fields, 0, 0);
        _safeNote.Location = new Point(0, 0);
        _safeNote.Padding = new Padding(3, 0, 0, 0);
        layout.Controls.Add(_safeNote, 0, 1);
        card.Controls.Add(layout);
        return card;
    }
    private Control BuildField(string caption, Control control, int width)
    {
        var panel = new Panel { Width = width, Height = 62, Margin = new Padding(4, 0, 12, 0) };
        var label = MakeLabel(caption, 8, MutedColor, FontStyle.Bold);
        label.Location = new Point(0, 0);
        control.Location = new Point(0, 23);
        control.Width = width - 5;
        control.Height = 34;
        panel.Controls.Add(label);
        panel.Controls.Add(control);
        return panel;
    }
    private Control BuildTargetCards()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = BackgroundColor, Margin = new Padding(0, 0, 0, 7) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Panel tempCard = BuildTargetCard("TEMP", "Arquivos temporários do usuário", out _tempCountLabel, out _tempBytesLabel);
        Panel crashCard = BuildTargetCard("CRASHDUMPS", "Relatórios locais de falhas", out _crashCountLabel, out _crashBytesLabel);
        layout.Controls.Add(tempCard, 0, 0);
        layout.Controls.Add(crashCard, 1, 0);
        return layout;
    }
    private Panel BuildTargetCard(string title, string description, out Label count, out Label bytes)
    {
        Panel card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(0, 0, 8, 0);
        card.Padding = new Padding(13, 7, 13, 7);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Color.Transparent, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty, Padding = Padding.Empty };
        left.Controls.Add(MakeLabel(title, 9, TextColor, FontStyle.Bold));
        left.Controls.Add(MakeLabel(description, 8, MutedColor));
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty, Padding = new Padding(0, 1, 0, 0) };
        count = MakeLabel("0 arquivos", 15, TextColor, FontStyle.Bold);
        count.AutoSize = true;
        bytes = MakeLabel("0 B", 8, MutedColor);
        right.Controls.Add(count);
        right.Controls.Add(bytes);
        layout.Controls.Add(left, 0, 0);
        layout.SetRowSpan(left, 2);
        layout.Controls.Add(right, 1, 0);
        layout.SetRowSpan(right, 2);
        card.Controls.Add(layout);
        return card;
    }
    private Control BuildCleanGridCard()
    {
        Panel card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(12);
        card.Margin = new Padding(0, 0, 0, 7);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.Transparent, Margin = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        heading.Controls.Add(MakeLabel("Prévia de arquivos", 11, TextColor, FontStyle.Bold), 0, 0);
        _selectionSummaryLabel.TextAlign = ContentAlignment.MiddleRight;
        heading.Controls.Add(_selectionSummaryLabel, 1, 0);
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = SurfaceColor, Margin = Padding.Empty };
        _cleanGrid.Dock = DockStyle.Fill;
        _cleanGrid.Visible = false;
        _cleanEmptyLabel.Dock = DockStyle.Fill;
        gridHost.Controls.Add(_cleanGrid);
        gridHost.Controls.Add(_cleanEmptyLabel);
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(gridHost, 0, 1);
        card.Controls.Add(layout);
        return card;
    }
    private Control BuildCleanActions()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = BackgroundColor, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 235));
        var info = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = BackgroundColor, Padding = new Padding(2, 10, 0, 0), Margin = Padding.Empty };
        info.Controls.Add(MakeLabel("Ação manual e confirmada", 9, TextColor, FontStyle.Bold));
        info.Controls.Add(MakeLabel("Somente os arquivos marcados serão processados.", 8, MutedColor));
        _applyButton.Dock = DockStyle.Fill;
        layout.Controls.Add(info, 0, 0);
        layout.Controls.Add(_applyButton, 1, 0);
        return layout;
    }
    // Página Restaurar
    private Panel BuildRestorePage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = BackgroundColor, Padding = new Padding(0, 8, 0, 0), Margin = Padding.Empty };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 85));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(BuildRestoreHeader(), 0, 0);
        page.Controls.Add(BuildRestoreGridCard(), 0, 1);
        return page;
    }
    private Control BuildRestoreHeader()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = BackgroundColor };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
        var description = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = BackgroundColor, Padding = new Padding(0, 5, 0, 0) };
        description.Controls.Add(MakeLabel("Restaurar arquivos", 16, TextColor, FontStyle.Bold));
        description.Controls.Add(MakeLabel("Histórico de exclusões do LimpadorTurbo. " + "Itens indisponíveis permanecem visíveis.", 8.5f, MutedColor));
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = BackgroundColor, Padding = new Padding(0, 9, 0, 0) };
        _restoreButton.Size = new Size(210, 40);
        _restoreRefreshButton.Size = new Size(120, 40);
        actions.Controls.Add(_restoreButton);
        actions.Controls.Add(_restoreRefreshButton);
        layout.Controls.Add(description, 0, 0);
        layout.Controls.Add(actions, 1, 0);
        return layout;
    }
    private Control BuildRestoreGridCard()
    {
        Panel card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(12);
        card.Margin = Padding.Empty;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.Transparent };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(MakeLabel("Histórico do aplicativo", 11, TextColor, FontStyle.Bold), 0, 0);
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = SurfaceColor };
        _restoreGrid.Dock = DockStyle.Fill;
        _restoreGrid.Visible = false;
        _restoreEmptyLabel.Dock = DockStyle.Fill;
        gridHost.Controls.Add(_restoreGrid);
        gridHost.Controls.Add(_restoreEmptyLabel);
        layout.Controls.Add(gridHost, 0, 1);
        card.Controls.Add(layout);
        return card;
    }
    // DataGridViews
    private void ConfigureCleanGrid()
    {
        ConfigureGridBase(_cleanGrid);
        AddCheckColumn(_cleanGrid);
        AddTextColumn(_cleanGrid, "target", "Alvo", 12);
        AddTextColumn(_cleanGrid, "size", "Tamanho", 11);
        AddTextColumn(_cleanGrid, "date", "Última atividade", 17);
        AddTextColumn(_cleanGrid, "path", "Caminho completo", 60);
        _cleanGrid.Columns["path"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
    }
    private void ConfigureRestoreGrid()
    {
        ConfigureGridBase(_restoreGrid);
        AddCheckColumn(_restoreGrid);
        AddTextColumn(_restoreGrid, "size", "Tamanho", 12);
        AddTextColumn(_restoreGrid, "date", "Excluído em", 18);
        AddTextColumn(_restoreGrid, "availability", "Estado", 14);
        AddTextColumn(_restoreGrid, "path", "Caminho original", 56);
        _restoreGrid.Columns["path"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
    }
    private void ConfigureGridBase(DataGridView grid)
    {
        grid.BackgroundColor = SurfaceColor;
        grid.BorderStyle = BorderStyle.None;
        grid.GridColor = BorderColor;
        grid.EnableHeadersVisualStyles = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AllowUserToOrderColumns = false;
        grid.MultiSelect = false;
        grid.ReadOnly = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowHeadersVisible = false;
        grid.ColumnHeadersHeight = 40;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.RowTemplate.Height = 35;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.Font = CreateFont(8.5f);
        grid.ColumnHeadersDefaultCellStyle.BackColor = CardColor;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = MutedColor;
        grid.ColumnHeadersDefaultCellStyle.Font = CreateFont(8f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = CardColor;
        grid.DefaultCellStyle.BackColor = SurfaceColor;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(19, 28, 38);
        grid.DefaultCellStyle.ForeColor = TextColor;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(35, 55, 70);
        grid.DefaultCellStyle.SelectionForeColor = TextColor;
        grid.DefaultCellStyle.Padding = new Padding(6, 3, 6, 3);
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.RowHeadersDefaultCellStyle.BackColor = SurfaceColor;
        grid.TabStop = true;
    }
    private static void AddCheckColumn(DataGridView grid)
    {
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "pick", HeaderText = "", Width = 42, MinimumWidth = 42, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, ThreeState = false, ReadOnly = false, SortMode = DataGridViewColumnSortMode.NotSortable });
    }
    private static void AddTextColumn(DataGridView grid, string name, string header, float fillWeight)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, ReadOnly = true, FillWeight = fillWeight, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
    }
    // Eventos
    private void WireEvents()
    {
        _cleanNavButton.Click += (_, _) => SelectPage(restore: false);
        _restoreNavButton.Click += async (_, _) => { SelectPage(restore: true); if (!_restoreLoaded) await RefreshRestoreAsync(); };
        _unitCombo.SelectedIndexChanged += (_, _) => OnFiltersChanged();
        _ageCombo.SelectedIndexChanged += (_, _) => OnFiltersChanged();
        _tempCheck.CheckedChanged += (_, _) => OnFiltersChanged();
        _crashCheck.CheckedChanged += (_, _) => OnFiltersChanged();
        _analyzeButton.Click += async (_, _) => await AnalyzeAsync();
        _cancelButton.Click += (_, _) => CancelScan();
        _applyButton.Click += async (_, _) => await ApplyAsync();
        _restoreRefreshButton.Click += async (_, _) => await RefreshRestoreAsync();
        _restoreButton.Click += async (_, _) => await RestoreSelectedAsync();
        _logsButton.Click += (_, _) => OpenLogs();
        ConfigureGridEvents(_cleanGrid, OnCleanSelectionChanged);
        ConfigureGridEvents(_restoreGrid, OnRestoreSelectionChanged);
    }
    private void ConfigureGridEvents(DataGridView grid, Action selectionChanged)
    {
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 0) selectionChanged(); };
        grid.DataError += (_, e) => { e.ThrowException = false; };
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            string path = Convert.ToString(grid.Rows[e.RowIndex].Cells[grid == _cleanGrid ? "path" : "path"].Value) ?? string.Empty;
            grid.Rows[e.RowIndex].Cells[0].Selected = true;
            grid.Rows[e.RowIndex].Cells[0].ToolTipText = path;
        };
    }
    private void OnFiltersChanged()
    {
        if (_initializing || _busy) return;
        ClearPreview("Filtros alterados. Faça uma nova análise.");
        UpdateAvailability();
    }
    private void OnCleanSelectionChanged() { UpdateActionButtons(); }
    private void OnRestoreSelectionChanged() { UpdateActionButtons(); }
    // Unidade e alvos seguros
    private void PopulateDrives()
    {
        var drives = new List<DriveChoice>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                if (!drive.IsReady) continue;
                string root = Path.GetPathRoot(drive.Name) ?? drive.Name;
                string display = $"{root}  ·  {FormatBytes(drive.AvailableFreeSpace)} livres";
                if (drives.Any(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase))) continue;
                drives.Add(new DriveChoice(root, display));
            }
            catch { }
        }
        foreach (TargetRoot root in _guard.Roots)
        {
            string? driveRoot = Path.GetPathRoot(root.FullPath);
            if (string.IsNullOrWhiteSpace(driveRoot)) continue;
            if (drives.Any(d => string.Equals(d.Root, driveRoot, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                var drive = new DriveInfo(driveRoot);
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                drives.Add(new DriveChoice(driveRoot, $"{driveRoot}  ·  {FormatBytes(drive.AvailableFreeSpace)} livres"));
            }
            catch { }
        }
        drives.Sort((a, b) => string.Compare(a.Root, b.Root, StringComparison.OrdinalIgnoreCase));
        foreach (DriveChoice drive in drives) _unitCombo.Items.Add(drive);
        if (drives.Count == 0) return;
        string? targetDrive = _guard.Roots.Select(root => Path.GetPathRoot(root.FullPath)).FirstOrDefault(root => !string.IsNullOrWhiteSpace(root));
        int selectedIndex = drives.FindIndex(d => string.Equals(d.Root, targetDrive, StringComparison.OrdinalIgnoreCase));
        _unitCombo.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
    }
    private bool HasSafeTargetsForSelection()
    {
        if (SelectedTargets == ScanTargetSelection.None) return false;
        string unit = SelectedUnit;
        if (string.IsNullOrWhiteSpace(unit)) return false;
        return _guard.Roots.Any(root =>
        {
            bool selectedTarget = root.Name switch
            {
                "Temp" => (SelectedTargets & ScanTargetSelection.Temp) != 0,
                "CrashDumps" => (SelectedTargets & ScanTargetSelection.CrashDumps) != 0,
                _ => false
            };
            if (!selectedTarget) return false;
            string? drive = Path.GetPathRoot(root.FullPath);
            return string.Equals(drive, unit, StringComparison.OrdinalIgnoreCase);
        });
    }
    private void UpdateAvailability()
    {
        if (SelectedTargets == ScanTargetSelection.None) { _safeNote.Text = "Selecione pelo menos um alvo permitido."; _safeNote.ForeColor = WarningColor; }
        else if (!HasSafeTargetsForSelection()) { _safeNote.Text = "Nenhum alvo seguro aqui. A unidade selecionada não contém Temp ou CrashDumps permitidos."; _safeNote.ForeColor = WarningColor; }
        else { _safeNote.Text = "Somente as raízes permitidas desta unidade serão verificadas."; _safeNote.ForeColor = MutedColor; }
        if (_manifest is null) { _safeNote.Text += " Histórico indisponível: limpeza bloqueada. " + (_manifestError ?? string.Empty); _safeNote.ForeColor = WarningColor; }
        if (_runningAsAdmin) { _safeNote.Text += " Execução como administrador: envio para a Lixeira desabilitado."; _safeNote.ForeColor = DangerColor; }
        UpdateActionButtons();
    }
    // Prévia
    private void ClearPreview(string message)
    {
        _lastScan = null;
        _cleanGrid.Rows.Clear();
        _cleanGrid.Visible = false;
        _cleanEmptyLabel.Text = message;
        _cleanEmptyLabel.Visible = true;
        _headerCountLabel.Text = "—";
        _headerBytesLabel.Text = "Aguardando análise";
        _tempCountLabel.Text = "0 arquivos"; _tempBytesLabel.Text = "0 B";
        _crashCountLabel.Text = "0 arquivos"; _crashBytesLabel.Text = "0 B";
        _selectionSummaryLabel.Text = "0 selecionados";
        UpdateActionButtons();
    }
    private void ShowScan(ScanResult scan, ISet<string>? preserveSelection = null)
    {
        _lastScan = scan;
        _cleanGrid.Rows.Clear();
        foreach (ScanCandidate candidate in scan.Candidates)
        {
            bool selected = preserveSelection is null || preserveSelection.Contains(candidate.FullPath);
            int rowIndex = _cleanGrid.Rows.Add(selected, candidate.TargetName, FormatBytes(candidate.SizeBytes), candidate.MostRecentUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), candidate.FullPath);
            DataGridViewRow row = _cleanGrid.Rows[rowIndex];
            row.Tag = candidate;
            row.Cells["path"].ToolTipText = candidate.FullPath;
        }
        _cleanGrid.Visible = scan.Candidates.Count > 0;
        _cleanEmptyLabel.Visible = scan.Candidates.Count == 0;
        _cleanEmptyLabel.Text = scan.Candidates.Count == 0 ? "Nenhum arquivo elegível encontrado.\n\n" + "Tente uma idade mínima menor ou outro alvo permitido." : string.Empty;
        _headerCountLabel.Text = $"{scan.Candidates.Count:N0} arquivos";
        _headerBytesLabel.Text = $"{FormatBytes(scan.TotalBytes)} em itens elegíveis";
        UpdateTargetCard(scan, "Temp", _tempCountLabel, _tempBytesLabel);
        UpdateTargetCard(scan, "CrashDumps", _crashCountLabel, _crashBytesLabel);
        UpdateSelectionSummary();
        if (scan.Skipped.Count > 0) _statusLabel.Text = $"Análise concluída. {scan.Skipped.Count:N0} item(ns) ignorado(s) por segurança.";
        else _statusLabel.Text = "Análise concluída. Nenhum arquivo foi modificado.";
        UpdateActionButtons();
    }
    private static void UpdateTargetCard(ScanResult scan, string target, Label count, Label bytes)
    {
        ScanCandidate[] candidates = scan.Candidates.Where(candidate => string.Equals(candidate.TargetName, target, StringComparison.OrdinalIgnoreCase)).ToArray();
        count.Text = $"{candidates.Length:N0} arquivos";
        bytes.Text = FormatBytes(candidates.Sum(candidate => candidate.SizeBytes));
    }
    private void UpdateSelectionSummary()
    {
        int count = GetSelectedCleanCandidates().Count;
        long bytes = GetSelectedCleanCandidates().Sum(candidate => candidate.SizeBytes);
        _selectionSummaryLabel.Text = $"{count:N0} selecionados  ·  {FormatBytes(bytes)}";
        UpdateActionButtons();
    }
    private List<ScanCandidate> GetSelectedCleanCandidates()
    {
        var result = new List<ScanCandidate>();
        foreach (DataGridViewRow row in _cleanGrid.Rows)
        {
            bool selected = Convert.ToBoolean(row.Cells["pick"].Value ?? false);
            if (!selected) continue;
            if (row.Tag is ScanCandidate candidate) result.Add(candidate);
        }
        return result;
    }
    // Verificação e cancelamento
    private bool TryBuildScanOptions(out ScanOptions? options)
    {
        options = null;
        if (!HasSafeTargetsForSelection()) { UpdateAvailability(); return false; }
        int ageDays = _ageCombo.SelectedIndex switch { 0 => 7, 1 => 14, 2 => 30, _ => -1 };
        if (ageDays < 0) { MessageBox.Show(this, "Escolha uma idade mínima válida.", "LimpadorTurbo", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        try { options = new ScanOptions(SelectedTargets, ageDays, SelectedUnit); return true; }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Opções inválidas", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
    }
    private async Task<ScanResult> RunScanAsync(ScanOptions options)
    {
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var progress = new Progress<ScanProgress>(value =>
        {
            if (_disposed || !IsHandleCreated || !_busy || !_scanning) return;
            _statusLabel.Text = $"Analisando · {value.FilesExamined:N0} examinados · " + $"{value.EligibleFiles:N0} elegíveis · " + $"{FormatBytes(value.EligibleBytes)}";
        });
        try { return await Task.Run(() => _scanner.Scan(DateTime.UtcNow, options, progress, cts.Token), cts.Token); }
        finally { if (ReferenceEquals(_scanCts, cts)) _scanCts = null; cts.Dispose(); }
    }
    private async Task AnalyzeAsync()
    {
        if (_busy) return;
        if (!TryBuildScanOptions(out ScanOptions? options)) return;
        ClearPreview("Analisando arquivos permitidos...");
        SetBusy(true, scanning: true, "Analisando. Nenhum arquivo será alterado.");
        try { ScanResult result = await RunScanAsync(options!); ShowScan(result); }
        catch (OperationCanceledException) { ClearPreview("Análise cancelada.\n\nNenhuma exclusão foi realizada."); _statusLabel.Text = "Análise cancelada. Nenhum arquivo foi alterado."; }
        catch (Exception ex) { ClearPreview("Não foi possível concluir a análise."); _statusLabel.Text = $"Erro na análise: {ex.Message}"; }
        finally { SetBusy(false, scanning: false, _statusLabel.Text); }
    }
    private void CancelScan()
    {
        if (!_scanning) return;
        _scanCts?.Cancel();
        _statusLabel.Text = "Cancelamento solicitado. Aguardando interrupção segura...";
    }
    // Envio para a Lixeira
    private async Task ApplyAsync()
    {
        if (_busy) return;
        if (_runningAsAdmin) { MessageBox.Show(this, "O LimpadorTurbo não permite envio para a Lixeira quando está executando como administrador.\n\n" + "Feche o aplicativo e abra normalmente.", "Execução não permitida", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (_manifest is null) { MessageBox.Show(this, "O histórico de exclusões não está disponível.\n\n" + "A operação foi bloqueada para preservar a segurança.", "Histórico indisponível", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        List<ScanCandidate> selectedBeforeScan = GetSelectedCleanCandidates();
        if (selectedBeforeScan.Count == 0) { MessageBox.Show(this, "Marque pelo menos um arquivo na prévia.", "Nenhum arquivo selecionado", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (!TryBuildScanOptions(out ScanOptions? options)) return;
        var selectedPaths = new HashSet<string>(selectedBeforeScan.Select(candidate => candidate.FullPath), StringComparer.OrdinalIgnoreCase);
        // Reanálise obrigatória para evitar usar uma prévia antiga.
        SetBusy(true, scanning: true, "Revalidando a seleção antes de enviar para a Lixeira...");
        ScanResult freshScan;
        try { freshScan = await RunScanAsync(options!); }
        catch (OperationCanceledException) { ClearPreview("Revalidação cancelada.\n\nNenhum arquivo foi enviado."); _statusLabel.Text = "Operação cancelada antes da exclusão."; SetBusy(false, scanning: false, _statusLabel.Text); return; }
        catch (Exception ex) { _statusLabel.Text = $"Falha na revalidação: {ex.Message}"; SetBusy(false, scanning: false, _statusLabel.Text); return; }
        List<ScanCandidate> confirmedSelection = freshScan.Candidates.Where(candidate => selectedPaths.Contains(candidate.FullPath)).ToList();
        ShowScan(freshScan, selectedPaths);
        SetBusy(false, scanning: false, _statusLabel.Text);
        if (confirmedSelection.Count == 0) { MessageBox.Show(this, "Nenhum dos arquivos selecionados continuou elegível após a revalidação.\n\n" + "Faça uma nova análise.", "Nada a enviar", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        long selectedBytes = confirmedSelection.Sum(candidate => candidate.SizeBytes);
        string unit = SelectedUnit;
        DialogResult confirmation = MessageBox.Show(this, $"UNIDADE: {unit}\n\n" + $"ARQUIVOS: {confirmedSelection.Count:N0}\n" + $"TAMANHO TOTAL: {FormatBytes(selectedBytes)}\n\n" + "Os arquivos selecionados serão movidos para a Lixeira do Windows.\n\n" + "A Lixeira não será esvaziada e esta operação não representa exclusão permanente.\n\n" + "Deseja continuar?", "Confirmar envio para a Lixeira", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (confirmation != DialogResult.Yes) { _statusLabel.Text = "Operação cancelada. Nada foi enviado para a Lixeira."; return; }
        SetBusy(true, scanning: false, "Enviando arquivos para a Lixeira...");
        try
        {
            string logPath = Path.Combine(LogDirectory(), $"limpador-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            DeletionManifest manifest = _manifest;
            ApplyResult result = await Task.Run(() =>
            {
                var deleter = new Deleter(_guard, new WindowsRecycleBin(), new WindowsRecyclePolicy(), manifest: manifest);
                return deleter.Apply(confirmedSelection, logPath, DateTime.UtcNow);
            });
            int skipped = result.Outcomes.Count(outcome => !outcome.Recycled);
            string summary = $"Movidos pra Lixeira: {result.RecycledCount:N0} arquivo(s), " + $"{FormatBytes(result.RecycledBytes)}.";
            if (skipped > 0) { summary += $"\n\nNão enviados: {skipped:N0}."; }
            if (result.Refused) { summary += $"\n\nOperação interrompida: {result.RefusalReason}"; }
            summary += $"\n\nLog: {logPath}";
            _statusLabel.Text = $"Movidos pra Lixeira: {result.RecycledCount:N0} · " + $"{FormatBytes(result.RecycledBytes)}";
            MessageBox.Show(this, summary, "Resultado da operação", MessageBoxButtons.OK, result.Refused ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            _restoreLoaded = false;
        }
        catch (Exception ex) { _statusLabel.Text = $"Erro ao enviar para a Lixeira: {ex.Message}"; MessageBox.Show(this, ex.Message, "Erro na operação", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { SetBusy(false, scanning: false, _statusLabel.Text); }
        // A prévia antiga não é mantida após uma operação destrutiva.
        await AnalyzeAsync();
    }
    // Restauração
    private async Task RefreshRestoreAsync()
    {
        if (_busy) return;
        if (_restorer is null)
        {
            _restoreGrid.Rows.Clear(); _restoreGrid.Visible = false; _restoreEmptyLabel.Visible = true;
            _restoreEmptyLabel.Text = "O histórico de restauração não está disponível.\n\n" + (_manifestError ?? "Não foi possível abrir o manifesto.");
            _statusLabel.Text = "Não foi possível consultar o histórico.";
            return;
        }
        SetBusy(true, scanning: false, "Consultando o histórico e a Lixeira do Windows...");
        try
        {
            IReadOnlyList<RestorableItem> items = await Task.Run(() => _restorer.ListRestorableItems());
            ShowRestoreItems(items);
            _restoreLoaded = true;
            int available = items.Count(item => item.IsAvailable);
            int unavailable = items.Count - available;
            _statusLabel.Text = $"Histórico: {items.Count:N0} · " + $"disponíveis: {available:N0} · " + $"indisponíveis: {unavailable:N0}";
        }
        catch (Exception ex)
        {
            _restoreGrid.Rows.Clear(); _restoreGrid.Visible = false; _restoreEmptyLabel.Visible = true;
            _restoreEmptyLabel.Text = $"Falha ao consultar o histórico.\n\n{ex.Message}";
            _statusLabel.Text = $"Erro na restauração: {ex.Message}";
        }
        finally { SetBusy(false, scanning: false, _statusLabel.Text); }
    }
    private void ShowRestoreItems(IReadOnlyList<RestorableItem> items)
    {
        _restoreGrid.Rows.Clear();
        foreach (RestorableItem item in items)
        {
            DeletionManifestEntry entry = item.Entry;
            int rowIndex = _restoreGrid.Rows.Add(false, FormatBytes(entry.SizeBytes), entry.DeletedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), item.IsAvailable ? "Disponível" : "Indisponível", entry.OriginalPath);
            DataGridViewRow row = _restoreGrid.Rows[rowIndex];
            row.Tag = item;
            row.Cells["path"].ToolTipText = entry.OriginalPath;
            row.Cells["availability"].ToolTipText = item.Detail;
            row.Cells["pick"].ReadOnly = !item.IsAvailable;
            if (!item.IsAvailable) { row.DefaultCellStyle.ForeColor = MutedColor; }
        }
        _restoreGrid.Visible = items.Count > 0;
        _restoreEmptyLabel.Visible = items.Count == 0;
        _restoreEmptyLabel.Text = "Nenhum arquivo do LimpadorTurbo aparece no histórico ativo.\n\n" + "Arquivos removidos da Lixeira externamente não são apagados do histórico.";
        UpdateActionButtons();
    }
    private List<string> GetSelectedRestoreIds()
    {
        var ids = new List<string>();
        foreach (DataGridViewRow row in _restoreGrid.Rows)
        {
            bool selected = Convert.ToBoolean(row.Cells["pick"].Value ?? false);
            if (!selected) continue;
            if (row.Tag is RestorableItem item && item.IsAvailable) ids.Add(item.Entry.Id);
        }
        return ids;
    }
    private async Task RestoreSelectedAsync()
    {
        if (_busy) return;
        if (_restorer is null) return;
        List<string> ids = GetSelectedRestoreIds();
        if (ids.Count == 0) { MessageBox.Show(this, "Selecione pelo menos um item disponível.", "Nenhum item selecionado", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        DialogResult confirmation = MessageBox.Show(this, $"Restaurar {ids.Count:N0} item(ns) para seus caminhos originais?\n\n" + "Arquivos já existentes nunca serão sobrescritos.\n" + "Itens indisponíveis não podem ser restaurados.", "Confirmar restauração", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (confirmation != DialogResult.Yes) return;
        SetBusy(true, scanning: false, "Restaurando itens selecionados...");
        IReadOnlyList<RestoreOutcome> outcomes;
        try
        {
            Restorer restorer = _restorer;
            outcomes = await Task.Run(() => restorer.RestoreSelected(ids, DateTime.UtcNow));
            int restored = outcomes.Count(outcome => outcome.Status == RestoreStatus.Restored);
            int failed = outcomes.Count - restored;
            _statusLabel.Text = $"Restaurados: {restored:N0} · " + $"não concluídos: {failed:N0}";
            _restoreLoaded = false;
        }
        catch (Exception ex) { _statusLabel.Text = $"Erro durante a restauração: {ex.Message}"; MessageBox.Show(this, ex.Message, "Erro na restauração", MessageBoxButtons.OK, MessageBoxIcon.Error); SetBusy(false, scanning: false, _statusLabel.Text); return; }
        finally { SetBusy(false, scanning: false, _statusLabel.Text); }
        // Reporta individualmente antes de atualizar a lista ativa.
        // Itens restaurados saem do manifesto ativo.
        string report = FormatRestoreReport(outcomes);
        MessageBox.Show(this, report, "Resultado da restauração", MessageBoxButtons.OK, outcomes.All(outcome => outcome.Status == RestoreStatus.Restored) ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        await RefreshRestoreAsync();
    }
    private static string FormatRestoreReport(IReadOnlyList<RestoreOutcome> outcomes)
    {
        var lines = new List<string> { $"Itens processados: {outcomes.Count:N0}", "" };
        foreach (RestoreOutcome outcome in outcomes.Take(12))
        {
            string name = Path.GetFileName(outcome.OriginalPath);
            if (string.IsNullOrWhiteSpace(name)) name = outcome.Id;
            lines.Add($"{name}: {GetRestoreStatusText(outcome.Status)}");
            lines.Add($"  {outcome.Detail}");
        }
        if (outcomes.Count > 12) { lines.Add(""); lines.Add($"Mais {outcomes.Count - 12:N0} resultado(s) não exibidos nesta janela."); }
        return string.Join(Environment.NewLine, lines);
    }
    private static string GetRestoreStatusText(RestoreStatus status)
    {
        return status switch
        {
            RestoreStatus.Restored => "Restaurado",
            RestoreStatus.Unavailable => "Indisponível",
            RestoreStatus.DestinationExists => "Destino já existe",
            RestoreStatus.Refused => "Recusado por segurança",
            RestoreStatus.Failed => "Falha na movimentação",
            RestoreStatus.NotFound => "Não consta no histórico ativo",
            RestoreStatus.ManifestUpdateFailed => "Arquivo restaurado, mas falhou a atualização do histórico",
            _ => "Estado desconhecido"
        };
    }
    // Estado geral da interface
    private void UpdateActionButtons()
    {
        bool canScan = !_busy && HasSafeTargetsForSelection();
        _analyzeButton.Enabled = canScan;
        _applyButton.Enabled = !_busy && !_runningAsAdmin && _manifest is not null && _lastScan is not null && HasSafeTargetsForSelection() && GetSelectedCleanCandidates().Count > 0;
        _restoreButton.Enabled = !_busy && _restorer is not null && GetSelectedRestoreIds().Count > 0;
        _restoreRefreshButton.Enabled = !_busy && _restorer is not null;
    }
    private void SetBusy(bool busy, bool scanning, string status)
    {
        _busy = busy; _scanning = scanning;
        _unitCombo.Enabled = !busy; _ageCombo.Enabled = !busy;
        _tempCheck.Enabled = !busy; _crashCheck.Enabled = !busy;
        _cleanGrid.Enabled = !busy; _restoreGrid.Enabled = !busy;
        _cleanNavButton.Enabled = !busy; _restoreNavButton.Enabled = !busy;
        _logsButton.Enabled = !busy;
        _cancelButton.Visible = busy && scanning;
        _cancelButton.Enabled = busy && scanning;
        _progressBar.Visible = busy && scanning;
        _progressBar.Style = scanning ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
        UseWaitCursor = busy;
        if (!string.IsNullOrWhiteSpace(status)) _statusLabel.Text = status;
        UpdateActionButtons();
        if (!busy) { _progressBar.Value = 0; }
    }
    private void SelectPage(bool restore)
    {
        if (_busy) return;
        _cleanPage.Visible = !restore;
        _restorePage.Visible = restore;
        if (restore) _restorePage.BringToFront(); else _cleanPage.BringToFront();
        UpdateNavigationStyles(restore);
    }
    private void UpdateNavigationStyles(bool restore)
    {
        StyleNavState(_cleanNavButton, !restore);
        StyleNavState(_restoreNavButton, restore);
    }
    private static void StyleNavState(Button button, bool selected)
    {
        button.BackColor = selected ? AccentDarkColor : BackgroundColor;
        button.ForeColor = selected ? AccentColor : MutedColor;
        button.FlatAppearance.MouseOverBackColor = selected ? AccentDarkColor : CardColor;
    }
    // Logs
    private static string LogDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(localAppData)) throw new InvalidOperationException("LocalApplicationData indisponível.");
        return Path.Combine(localAppData, "LimpadorTurbo", "logs");
    }
    private void OpenLogs()
    {
        try
        {
            string directory = LogDirectory();
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, $"Não foi possível abrir a pasta de logs.\n\n{ex.Message}", "LimpadorTurbo", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
    // Componentes visuais
    private Panel CreateCard()
    {
        var panel = new Panel { BackColor = CardColor, Padding = Padding.Empty, Margin = Padding.Empty };
        panel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(BorderColor, 1);
            Rectangle bounds = panel.ClientRectangle;
            bounds.Width -= 1; bounds.Height -= 1;
            if (bounds.Width > 0 && bounds.Height > 0) e.Graphics.DrawRectangle(pen, bounds);
        };
        return panel;
    }
    private Label MakeLabel(string text, float size, Color color, FontStyle style = FontStyle.Regular)
    {
        return new Label { AutoSize = true, Text = text, ForeColor = color, BackColor = Color.Transparent, Font = CreateFont(size, style), UseMnemonic = false };
    }
    private Font CreateFont(float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font(_fontName, size, style, GraphicsUnit.Point);
        _ownedFonts.Add(font);
        return font;
    }
    private static string ResolveFontName()
    {
        try
        {
            string[] installed = FontFamily.Families.Select(family => family.Name).ToArray();
            if (installed.Contains("Segoe UI Variable Text", StringComparer.OrdinalIgnoreCase)) return "Segoe UI Variable Text";
            if (installed.Contains("Segoe UI", StringComparer.OrdinalIgnoreCase)) return "Segoe UI";
        }
        catch { }
        return "Segoe UI";
    }
    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{(long)value:N0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }
    private sealed record DriveChoice(string Root, string Display)
    {
        public override string ToString() => Display;
    }
    // DWM: título escuro e cantos arredondados
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20
            int darkMode = 1;
            DwmSetWindowAttribute(Handle, 20, ref darkMode, sizeof(int));
            // DWMWA_WINDOW_CORNER_PREFERENCE = 33
            // DWMWCP_ROUND = 2
            int cornerPreference = 2;
            DwmSetWindowAttribute(Handle, 33, ref cornerPreference, sizeof(int));
        }
        catch { }
    }
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);
    // Ciclo de vida
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _scanCts?.Cancel();
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _scanCts?.Cancel();
            _scanCts?.Dispose();
            // Primeiro os controles; depois as fontes de propriedade do formulário.
            base.Dispose(true);
            foreach (Font font in _ownedFonts) font.Dispose();
            _ownedFonts.Clear();
            return;
        }
        base.Dispose(disposing);
    }
}
