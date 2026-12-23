using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using LimpadorTurbo;

namespace LimpadorTurbo.App;

public sealed class MainForm : Form
{
    // ============================================================
    // Paleta
    // ============================================================

    private static readonly Color BackgroundColor = Color.FromArgb(8, 11, 16);
    private static readonly Color SurfaceColor = Color.FromArgb(13, 19, 27);
    private static readonly Color CardColor = Color.FromArgb(18, 27, 37);
    private static readonly Color CardTopColor = Color.FromArgb(23, 34, 46);
    private static readonly Color InputColor = Color.FromArgb(12, 19, 27);
    private static readonly Color BorderColor = Color.FromArgb(43, 59, 75);
    private static readonly Color TextColor = Color.FromArgb(235, 242, 248);
    private static readonly Color MutedColor = Color.FromArgb(139, 155, 171);
    private static readonly Color AccentColor = Color.FromArgb(62, 215, 161);
    private static readonly Color AccentLightColor = Color.FromArgb(104, 235, 186);
    private static readonly Color AccentDarkColor = Color.FromArgb(19, 62, 52);
    private static readonly Color WarningColor = Color.FromArgb(237, 190, 103);
    private static readonly Color DangerColor = Color.FromArgb(239, 116, 131);
    private static readonly Color BlueColor = Color.FromArgb(105, 166, 245);

    private readonly List<Font> _ownedFonts = new();
    private readonly string _fontName;

    // ============================================================
    // Núcleo (inalterado)
    // ============================================================

    private readonly IReadOnlyList<TargetRoot> _roots;
    private readonly PathGuard _guard;
    private readonly Scanner _scanner;
    private readonly DeletionManifest? _manifest;
    private readonly Restorer? _restorer;
    private readonly string? _manifestError;
    private readonly bool _runningAsAdmin;

    // ============================================================
    // Estado (inalterado)
    // ============================================================

    private ScanResult? _lastScan;
    private CancellationTokenSource? _scanCts;
    private bool _busy;
    private bool _scanning;
    private bool _initializing;
    private bool _restoreLoaded;
    private bool _disposed;

    // ============================================================
    // Navegação
    // ============================================================

    private readonly PremiumButton _cleanNavButton = new() { NavigationStyle = true, Icon = UiIcon.Clean };
    private readonly PremiumButton _restoreNavButton = new() { NavigationStyle = true, Icon = UiIcon.Restore };
    private readonly Panel _pageHost = new();
    private Panel _cleanPage = null!;
    private Panel _restorePage = null!;

    // Cabeçalho
    private readonly Label _headerCountLabel = new();
    private readonly Label _headerBytesLabel = new();

    // Limpeza
    private readonly PremiumComboBox _unitCombo = new() { LeadingIcon = UiIcon.Drive };
    private readonly PremiumCheckBox _tempCheck = new();
    private readonly PremiumCheckBox _crashCheck = new();
    private readonly PremiumComboBox _ageCombo = new() { LeadingIcon = UiIcon.Clock };
    private readonly PremiumButton _analyzeButton = new() { Icon = UiIcon.Search, IsPrimary = true };
    private readonly PremiumButton _cancelButton = new() { Icon = UiIcon.Cancel };
    private readonly PremiumButton _applyButton = new() { Icon = UiIcon.Trash, IsPrimary = true };
    private readonly Label _safeNote = new();
    private Label _tempCountLabel = new();
    private Label _tempBytesLabel = new();
    private Label _crashCountLabel = new();
    private Label _crashBytesLabel = new();
    private readonly Label _selectionSummaryLabel = new();
    private readonly DataGridView _cleanGrid = new();
    private readonly EmptyStatePanel _cleanEmptyLabel = new() { Icon = UiIcon.Search };

    // Restauração
    private readonly PremiumButton _restoreRefreshButton = new() { Icon = UiIcon.Refresh };
    private readonly PremiumButton _restoreButton = new() { Icon = UiIcon.Restore, IsPrimary = true };
    private readonly DataGridView _restoreGrid = new();
    private readonly EmptyStatePanel _restoreEmptyLabel = new() { Icon = UiIcon.History };

    // Rodapé
    private readonly Label _statusLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly PremiumButton _logsButton = new() { Icon = UiIcon.Folder };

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

    // ============================================================
    // Construção
    // ============================================================

    public MainForm()
    {
        _fontName = ResolveFontName();

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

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
        ClientSize = new Size(1280, 820);
        MinimumSize = new Size(1180, 760);

        _roots = Targets.GetDefaultRoots();
        _guard = new PathGuard(_roots);
        _scanner = new Scanner(_guard);

        try
        {
            _manifest = DeletionManifest.CreateDefault();
            _restorer = new Restorer(_manifest, _guard, new WindowsRecycleCatalog());
        }
        catch (Exception ex)
        {
            _manifestError = ex.Message;
        }

        try
        {
            _runningAsAdmin = Deleter.IsRunningAsAdmin();
        }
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

    // ============================================================
    // Inicialização dos controles
    // ============================================================

    private void InitializeControls()
    {
        _unitCombo.Font = CreateFont(9f);
        _ageCombo.Font = CreateFont(9f);

        ConfigureCheckBox(_tempCheck, "Temp");
        ConfigureCheckBox(_crashCheck, "CrashDumps");

        ConfigureButton(_analyzeButton, primary: true);
        _analyzeButton.Text = "Analisar";

        ConfigureButton(_cancelButton);
        _cancelButton.Text = "Cancelar";
        _cancelButton.BackColor = SurfaceColor;
        _cancelButton.ForeColor = WarningColor;
        _cancelButton.Visible = false;

        ConfigureButton(_applyButton, primary: true);
        _applyButton.Text = "Enviar pra Lixeira";
        _applyButton.Size = new Size(242, 48);
        _applyButton.Enabled = false;

        ConfigureButton(_restoreRefreshButton);
        _restoreRefreshButton.Text = "Atualizar histórico";
        _restoreRefreshButton.Size = new Size(150, 42);

        ConfigureButton(_restoreButton, primary: true);
        _restoreButton.Text = "Restaurar selecionados";
        _restoreButton.Size = new Size(218, 42);
        _restoreButton.Enabled = false;

        ConfigureButton(_logsButton);
        _logsButton.Text = "Abrir logs";
        _logsButton.Size = new Size(112, 36);

        _safeNote.AutoSize = false;
        _safeNote.Dock = DockStyle.Fill;
        _safeNote.ForeColor = MutedColor;
        _safeNote.TextAlign = ContentAlignment.MiddleLeft;
        _safeNote.Font = CreateFont(8.5f);
        _safeNote.Padding = new Padding(3, 0, 0, 0);

        _selectionSummaryLabel.AutoSize = true;
        _selectionSummaryLabel.ForeColor = MutedColor;
        _selectionSummaryLabel.Font = CreateFont(8.5f);
        _selectionSummaryLabel.Text = "0 selecionados";

        _headerCountLabel.AutoSize = true;
        _headerCountLabel.Text = "0 arquivos";
        _headerCountLabel.Font = CreateFont(25, FontStyle.Bold);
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

        ConfigureEmptyLabel(
            _cleanEmptyLabel,
            "Sua prévia aparecerá aqui.\n\n" +
            "Os arquivos só serão enviados para a Lixeira após sua confirmação.");

        ConfigureEmptyLabel(
            _restoreEmptyLabel,
            "Nenhum item no histórico de restauração.\n\n" +
            "Arquivos enviados para a Lixeira pelo LimpadorTurbo aparecerão aqui.");

        ConfigureNavButton(_cleanNavButton);
        ConfigureNavButton(_restoreNavButton);
    }

    private void ConfigureCheckBox(PremiumCheckBox checkBox, string text)
    {
        checkBox.Text = text;
        checkBox.AutoSize = false;
        checkBox.Size = new Size(126, 34);
        checkBox.ForeColor = TextColor;
        checkBox.BackColor = Color.Transparent;
        checkBox.Font = CreateFont(9f, FontStyle.Bold);
        checkBox.Margin = new Padding(0, 4, 12, 0);
        checkBox.Cursor = Cursors.Hand;
    }

    private void ConfigureButton(PremiumButton button, bool primary = false)
    {
        button.IsPrimary = primary;
        button.Font = CreateFont(9f, primary ? FontStyle.Bold : FontStyle.Regular);
        button.ForeColor = primary ? BackgroundColor : TextColor;
        button.BackColor = primary ? AccentColor : SurfaceColor;
        button.Cursor = Cursors.Hand;
        button.Height = 40;
        button.AutoSize = false;
        button.Padding = new Padding(12, 0, 12, 0);
    }

    private void ConfigureNavButton(PremiumButton button)
    {
        button.NavigationStyle = true;
        button.Size = new Size(148, 44);
        button.Font = CreateFont(9.5f, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        button.Padding = new Padding(12, 0, 12, 0);
    }

    private void ConfigureEmptyLabel(EmptyStatePanel panel, string text)
    {
        panel.Dock = DockStyle.Fill;
        panel.BackColor = SurfaceColor;
        panel.ForeColor = MutedColor;
        panel.Font = CreateFont(9.5f);
        panel.Text = text;
        panel.Visible = true;
    }

    // ============================================================
    // Construção da janela
    // ============================================================

    private void BuildInterface()
    {
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = BackgroundColor,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(28, 20, 28, 16),
            Margin = Padding.Empty
        };

        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 122));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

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
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = BackgroundColor,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));

        var brand = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = BackgroundColor,
            Padding = new Padding(0, 18, 0, 8),
            Margin = Padding.Empty
        };

        var logo = new TurboLogo
        {
            Size = new Size(66, 66),
            Margin = new Padding(0, 1, 18, 0)
        };

        var brandText = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            BackColor = BackgroundColor,
            Margin = Padding.Empty,
            Padding = new Padding(0, 1, 0, 0)
        };

        brandText.Controls.Add(MakeLabel(
            "LIMPADOR DE ARQUIVOS SEGURO",
            8,
            AccentColor,
            FontStyle.Bold));

        brandText.Controls.Add(MakeLabel(
            "LimpadorTurbo",
            27,
            TextColor,
            FontStyle.Bold));

        brandText.Controls.Add(MakeLabel(
            "Limpeza controlada. Restauração pelo histórico do aplicativo.",
            8.5f,
            MutedColor));

        brand.Controls.Add(logo);
        brand.Controls.Add(brandText);

        PremiumCard summaryCard = CreateCard();
        summaryCard.Dock = DockStyle.Fill;
        summaryCard.Margin = new Padding(14, 8, 0, 8);
        summaryCard.Padding = new Padding(20, 12, 20, 12);

        var summaryLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        summaryLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        summaryLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        summaryLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var metricLeft = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        metricLeft.Controls.Add(MakeLabel(
            "ARQUIVOS ELEGÍVEIS",
            8,
            MutedColor,
            FontStyle.Bold));

        metricLeft.Controls.Add(_headerCountLabel);

        var metricRight = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(14, 2, 0, 0)
        };

        metricRight.Controls.Add(MakeLabel(
            "TAMANHO ANALISADO",
            8,
            MutedColor,
            FontStyle.Bold));

        metricRight.Controls.Add(_headerBytesLabel);

        var ready = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(0, 3, 0, 0)
        };

        var readyDot = new StatusDot { Accent = AccentColor, Surface = CardColor, Size = new Size(8, 8), Margin = new Padding(0, 5, 7, 0) };
        ready.Controls.Add(readyDot);
        ready.Controls.Add(MakeLabel("SOB DEMANDA", 7.5f, MutedColor, FontStyle.Bold));
        metricRight.Controls.Add(ready);

        summaryLayout.Controls.Add(metricLeft, 0, 0);
        summaryLayout.Controls.Add(metricRight, 1, 0);

        summaryCard.Controls.Add(summaryLayout);

        layout.Controls.Add(brand, 0, 0);
        layout.Controls.Add(summaryCard, 1, 0);
        return layout;
    }

    private Control BuildNavigation()
    {
        var nav = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = BackgroundColor,
            Padding = new Padding(0, 7, 0, 7),
            Margin = Padding.Empty
        };

        _cleanNavButton.Text = "Limpar";
        _restoreNavButton.Text = "Restaurar";

        UpdateNavigationStyles(false);

        nav.Controls.Add(_cleanNavButton);
        nav.Controls.Add(_restoreNavButton);
        return nav;
    }

    private Control BuildFooter()
    {
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = BackgroundColor,
            Margin = Padding.Empty,
            Padding = new Padding(0, 4, 0, 0)
        };

        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 205));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));

        var statusHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = BackgroundColor,
            Padding = new Padding(2, 0, 8, 0),
            Margin = Padding.Empty
        };

        var statusDot = new StatusDot { Accent = AccentColor, Size = new Size(7, 7), Margin = new Padding(0, 13, 9, 0) };
        _statusLabel.Dock = DockStyle.Fill;
        statusHost.Controls.Add(statusDot);
        statusHost.Controls.Add(_statusLabel);

        footer.Controls.Add(statusHost, 0, 0);
        footer.Controls.Add(_progressBar, 1, 0);
        footer.Controls.Add(_logsButton, 2, 0);
        return footer;
    }

    // ============================================================
    // Página Limpar
    // ============================================================

    private Panel BuildCleanPage()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = BackgroundColor,
            Padding = new Padding(0, 5, 0, 0),
            Margin = Padding.Empty
        };

        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 126));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));

        page.Controls.Add(BuildOptionsCard(), 0, 0);
        page.Controls.Add(BuildTargetCards(), 0, 1);
        page.Controls.Add(BuildCleanGridCard(), 0, 2);
        page.Controls.Add(BuildCleanActions(), 0, 3);
        return page;
    }

    private Control BuildOptionsCard()
    {
        PremiumCard card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(18, 12, 18, 10);
        card.Margin = new Padding(0, 0, 0, 10);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var fields = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            BackColor = Color.Transparent
        };

        _unitCombo.Width = 238;
        _unitCombo.Height = 40;
        _ageCombo.Width = 132;
        _ageCombo.Height = 40;

        fields.Controls.Add(BuildField("UNIDADE", _unitCombo, 258));

        var targetField = new Panel
        {
            Width = 292,
            Height = 70,
            Margin = new Padding(8, 0, 18, 0),
            BackColor = CardColor
        };

        var targetCaption = MakeLabel("ALVOS PERMITIDOS", 8, MutedColor, FontStyle.Bold);
        targetCaption.Location = new Point(0, 1);

        var targetChecks = new FlowLayoutPanel
        {
            Location = new Point(0, 28),
            Size = new Size(290, 36),
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = CardColor,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        targetChecks.Controls.Add(_tempCheck);
        targetChecks.Controls.Add(_crashCheck);
        targetField.Controls.Add(targetCaption);
        targetField.Controls.Add(targetChecks);
        fields.Controls.Add(targetField);

        fields.Controls.Add(BuildField("IDADE MÍNIMA", _ageCombo, 148));

        var actions = new Panel
        {
            Width = 244,
            Height = 70,
            Margin = new Padding(8, 0, 0, 0),
            BackColor = CardColor
        };

        var actionCaption = MakeLabel("VERIFICAÇÃO", 8, MutedColor, FontStyle.Bold);
        actionCaption.Location = new Point(0, 1);

        _analyzeButton.Size = new Size(133, 40);
        _cancelButton.Size = new Size(96, 40);
        _analyzeButton.Location = new Point(0, 27);
        _cancelButton.Location = new Point(140, 27);

        actions.Controls.Add(actionCaption);
        actions.Controls.Add(_analyzeButton);
        actions.Controls.Add(_cancelButton);
        fields.Controls.Add(actions);

        layout.Controls.Add(fields, 0, 0);
        layout.Controls.Add(_safeNote, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    private Control BuildField(string caption, Control control, int width)
    {
        var panel = new Panel
        {
            Width = width,
            Height = 70,
            Margin = new Padding(5, 0, 13, 0),
            BackColor = CardColor
        };

        var label = MakeLabel(caption, 8, MutedColor, FontStyle.Bold);
        label.Location = new Point(1, 1);

        control.Location = new Point(0, 27);
        control.Width = width - 5;
        control.Height = 40;

        panel.Controls.Add(label);
        panel.Controls.Add(control);
        return panel;
    }

    private Control BuildTargetCards()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BackgroundColor,
            Margin = new Padding(0, 0, 0, 9)
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        Panel tempCard = BuildTargetCard(
            "TEMP",
            "Arquivos temporários do usuário",
            UiIcon.Temp,
            out _tempCountLabel,
            out _tempBytesLabel);

        Panel crashCard = BuildTargetCard(
            "CRASHDUMPS",
            "Relatórios locais de falhas",
            UiIcon.Crash,
            out _crashCountLabel,
            out _crashBytesLabel);

        tempCard.Margin = new Padding(0, 0, 7, 0);
        crashCard.Margin = new Padding(7, 0, 0, 0);

        layout.Controls.Add(tempCard, 0, 0);
        layout.Controls.Add(crashCard, 1, 0);
        return layout;
    }

    private Panel BuildTargetCard(
        string title,
        string description,
        UiIcon icon,
        out Label count,
        out Label bytes)
    {
        PremiumCard card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(18, 12, 18, 12);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));

        var iconHost = new IconTile
        {
            Icon = icon,
            Accent = icon == UiIcon.Crash ? BlueColor : AccentColor,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 14, 2)
        };

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(0, 2, 0, 0)
        };

        left.Controls.Add(MakeLabel(title, 9.5f, TextColor, FontStyle.Bold));
        left.Controls.Add(MakeLabel(description, 8.5f, MutedColor));

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(8, 1, 0, 0)
        };

        count = MakeLabel("0 arquivos", 17, TextColor, FontStyle.Bold);
        bytes = MakeLabel("0 B", 8.5f, MutedColor);
        right.Controls.Add(count);
        right.Controls.Add(bytes);

        layout.Controls.Add(iconHost, 0, 0);
        layout.Controls.Add(left, 1, 0);
        layout.Controls.Add(right, 2, 0);

        card.Controls.Add(layout);
        return card;
    }

    private Control BuildCleanGridCard()
    {
        PremiumCard card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(16, 13, 16, 14);
        card.Margin = new Padding(0, 0, 0, 8);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));

        var titleHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(1, 2, 0, 0)
        };

        var accentLine = new Panel
        {
            BackColor = AccentColor,
            Size = new Size(3, 19),
            Margin = new Padding(0, 2, 10, 0)
        };

        titleHost.Controls.Add(accentLine);
        titleHost.Controls.Add(MakeLabel("Prévia de arquivos", 11, TextColor, FontStyle.Bold));

        _selectionSummaryLabel.TextAlign = ContentAlignment.MiddleRight;
        heading.Controls.Add(titleHost, 0, 0);
        heading.Controls.Add(_selectionSummaryLabel, 1, 0);

        var gridHost = new RoundedSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = SurfaceColor,
            Margin = Padding.Empty,
            Padding = new Padding(2)
        };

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
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BackgroundColor,
            Margin = Padding.Empty
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 254));

        var info = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = BackgroundColor,
            Padding = new Padding(3, 10, 0, 0),
            Margin = Padding.Empty
        };

        info.Controls.Add(MakeLabel(
            "Ação manual e confirmada",
            9,
            TextColor,
            FontStyle.Bold));

        info.Controls.Add(MakeLabel(
            "Somente os arquivos marcados serão processados.",
            8,
            MutedColor));

        _applyButton.Dock = DockStyle.Fill;
        layout.Controls.Add(info, 0, 0);
        layout.Controls.Add(_applyButton, 1, 0);
        return layout;
    }

    // ============================================================
    // Página Restaurar
    // ============================================================

    private Panel BuildRestorePage()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = BackgroundColor,
            Padding = new Padding(0, 5, 0, 0),
            Margin = Padding.Empty
        };

        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(BuildRestoreHeader(), 0, 0);
        page.Controls.Add(BuildRestoreGridCard(), 0, 1);
        return page;
    }

    private Control BuildRestoreHeader()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BackgroundColor,
            Margin = Padding.Empty
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 430));

        var description = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = BackgroundColor,
            Padding = new Padding(2, 5, 0, 0),
            Margin = Padding.Empty
        };

        description.Controls.Add(MakeLabel(
            "Restaurar arquivos",
            17,
            TextColor,
            FontStyle.Bold));

        description.Controls.Add(MakeLabel(
            "Histórico de exclusões do LimpadorTurbo. " +
            "Itens indisponíveis permanecem visíveis.",
            8.5f,
            MutedColor));

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = BackgroundColor,
            Padding = new Padding(0, 12, 0, 0),
            Margin = Padding.Empty
        };

        actions.Controls.Add(_restoreButton);
        actions.Controls.Add(_restoreRefreshButton);
        layout.Controls.Add(description, 0, 0);
        layout.Controls.Add(actions, 1, 0);
        return layout;
    }

    private Control BuildRestoreGridCard()
    {
        PremiumCard card = CreateCard();
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(16, 13, 16, 14);
        card.Margin = Padding.Empty;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = new Padding(1, 2, 0, 0)
        };

        titleHost.Controls.Add(new Panel
        {
            BackColor = BlueColor,
            Size = new Size(3, 19),
            Margin = new Padding(0, 2, 10, 0)
        });

        titleHost.Controls.Add(MakeLabel(
            "Histórico do aplicativo",
            11,
            TextColor,
            FontStyle.Bold));

        var gridHost = new RoundedSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = SurfaceColor,
            Margin = Padding.Empty,
            Padding = new Padding(2)
        };

        _restoreGrid.Dock = DockStyle.Fill;
        _restoreGrid.Visible = false;
        _restoreEmptyLabel.Dock = DockStyle.Fill;

        gridHost.Controls.Add(_restoreGrid);
        gridHost.Controls.Add(_restoreEmptyLabel);

        layout.Controls.Add(titleHost, 0, 0);
        layout.Controls.Add(gridHost, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    // ============================================================
    // DataGridViews
    // ============================================================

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
        grid.GridColor = Color.FromArgb(31, 44, 57);
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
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
        grid.ColumnHeadersHeight = 44;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.RowTemplate.Height = 40;
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.Font = CreateFont(8.5f);
        grid.ColumnHeadersDefaultCellStyle.BackColor = InputColor;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = MutedColor;
        grid.ColumnHeadersDefaultCellStyle.Font = CreateFont(8f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = InputColor;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = MutedColor;
        grid.DefaultCellStyle.BackColor = SurfaceColor;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(16, 24, 33);
        grid.DefaultCellStyle.ForeColor = TextColor;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 51, 62);
        grid.DefaultCellStyle.SelectionForeColor = TextColor;
        grid.DefaultCellStyle.Padding = new Padding(9, 5, 9, 5);
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.RowHeadersDefaultCellStyle.BackColor = SurfaceColor;
        grid.TabStop = true;
    }

    private static void AddCheckColumn(DataGridView grid)
    {
        grid.Columns.Add(new PremiumCheckBoxColumn
        {
            Name = "pick",
            HeaderText = "",
            Width = 48,
            MinimumWidth = 48,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ThreeState = false,
            ReadOnly = false,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    private static void AddTextColumn(DataGridView grid, string name, string header, float fillWeight)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            ReadOnly = true,
            FillWeight = fillWeight,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    // ============================================================
    // Eventos
    // ============================================================

    private void WireEvents()
    {
        _cleanNavButton.Click += (_, _) => SelectPage(restore: false);
        _restoreNavButton.Click += async (_, _) =>
        {
            SelectPage(restore: true);
            if (!_restoreLoaded) await RefreshRestoreAsync();
        };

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
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };

        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 0)
                selectionChanged();
        };

        grid.DataError += (_, e) => e.ThrowException = false;

        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            string path = Convert.ToString(grid.Rows[e.RowIndex].Cells["path"].Value) ?? string.Empty;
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

    private void OnCleanSelectionChanged() => UpdateSelectionSummary();
    private void OnRestoreSelectionChanged() => UpdateActionButtons();

    // ============================================================
    // Unidade e alvos seguros (inalterado)
    // ============================================================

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

                if (drives.Any(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase)))
                    continue;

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

        string? targetDrive = _guard.Roots
            .Select(root => Path.GetPathRoot(root.FullPath))
            .FirstOrDefault(root => !string.IsNullOrWhiteSpace(root));

        int selectedIndex = drives.FindIndex(d =>
            string.Equals(d.Root, targetDrive, StringComparison.OrdinalIgnoreCase));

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
        if (SelectedTargets == ScanTargetSelection.None)
        {
            _safeNote.Text = "Selecione pelo menos um alvo permitido.";
            _safeNote.ForeColor = WarningColor;
        }
        else if (!HasSafeTargetsForSelection())
        {
            _safeNote.Text = "Nenhum alvo seguro aqui. A unidade selecionada não contém Temp ou CrashDumps permitidos.";
            _safeNote.ForeColor = WarningColor;
        }
        else
        {
            _safeNote.Text = "Somente as raízes permitidas desta unidade serão verificadas.";
            _safeNote.ForeColor = MutedColor;
        }

        if (_manifest is null)
        {
            _safeNote.Text += " Histórico indisponível: limpeza bloqueada. " + (_manifestError ?? string.Empty);
            _safeNote.ForeColor = WarningColor;
        }

        if (_runningAsAdmin)
        {
            _safeNote.Text += " Execução como administrador: envio para a Lixeira desabilitado.";
            _safeNote.ForeColor = DangerColor;
        }

        UpdateActionButtons();
    }

    // ============================================================
    // Prévia (lógica preservada)
    // ============================================================

    private void ClearPreview(string message)
    {
        _lastScan = null;
        _cleanGrid.Rows.Clear();
        _cleanGrid.Visible = false;
        _cleanEmptyLabel.Text = message;
        _cleanEmptyLabel.Visible = true;
        _headerCountLabel.Text = "—";
        _headerBytesLabel.Text = "Aguardando análise";
        _tempCountLabel.Text = "0 arquivos";
        _tempBytesLabel.Text = "0 B";
        _crashCountLabel.Text = "0 arquivos";
        _crashBytesLabel.Text = "0 B";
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
            int rowIndex = _cleanGrid.Rows.Add(
                selected,
                candidate.TargetName,
                FormatBytes(candidate.SizeBytes),
                candidate.MostRecentUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                candidate.FullPath);

            DataGridViewRow row = _cleanGrid.Rows[rowIndex];
            row.Tag = candidate;
            row.Cells["path"].ToolTipText = candidate.FullPath;
        }

        _cleanGrid.Visible = scan.Candidates.Count > 0;
        _cleanEmptyLabel.Visible = scan.Candidates.Count == 0;
        _cleanEmptyLabel.Text = scan.Candidates.Count == 0
            ? "Nenhum arquivo elegível encontrado.\n\n" + "Tente uma idade mínima menor ou outro alvo permitido."
            : string.Empty;

        _headerCountLabel.Text = $"{scan.Candidates.Count:N0} arquivos";
        _headerBytesLabel.Text = $"{FormatBytes(scan.TotalBytes)} em itens elegíveis";

        UpdateTargetCard(scan, "Temp", _tempCountLabel, _tempBytesLabel);
        UpdateTargetCard(scan, "CrashDumps", _crashCountLabel, _crashBytesLabel);
        UpdateSelectionSummary();

        if (scan.Skipped.Count > 0)
            _statusLabel.Text = $"Análise concluída. {scan.Skipped.Count:N0} item(ns) ignorado(s) por segurança.";
        else
            _statusLabel.Text = "Análise concluída. Nenhum arquivo foi modificado.";

        UpdateActionButtons();
    }

    private static void UpdateTargetCard(ScanResult scan, string target, Label count, Label bytes)
    {
        ScanCandidate[] candidates = scan.Candidates
            .Where(candidate => string.Equals(candidate.TargetName, target, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        count.Text = $"{candidates.Length:N0} arquivos";
        bytes.Text = FormatBytes(candidates.Sum(candidate => candidate.SizeBytes));
    }

    private void UpdateSelectionSummary()
    {
        List<ScanCandidate> selected = GetSelectedCleanCandidates();
        int count = selected.Count;
        long bytes = selected.Sum(candidate => candidate.SizeBytes);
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

    // ============================================================
    // Verificação e cancelamento (inalterado)
    // ============================================================

    private bool TryBuildScanOptions(out ScanOptions? options)
    {
        options = null;
        if (!HasSafeTargetsForSelection())
        {
            UpdateAvailability();
            return false;
        }

        int ageDays = _ageCombo.SelectedIndex switch { 0 => 7, 1 => 14, 2 => 30, _ => -1 };
        if (ageDays < 0)
        {
            MessageBox.Show(this, "Escolha uma idade mínima válida.", "LimpadorTurbo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        try
        {
            options = new ScanOptions(SelectedTargets, ageDays, SelectedUnit);
            return true;
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, "Opções inválidas", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private async Task<ScanResult> RunScanAsync(ScanOptions options)
    {
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        var progress = new Progress<ScanProgress>(value =>
        {
            if (_disposed || !IsHandleCreated || !_busy || !_scanning) return;
            _statusLabel.Text = $"Analisando · {value.FilesExamined:N0} examinados · " +
                                $"{value.EligibleFiles:N0} elegíveis · {FormatBytes(value.EligibleBytes)}";
        });

        try
        {
            return await Task.Run(
                () => _scanner.Scan(DateTime.UtcNow, options, progress, cts.Token),
                cts.Token);
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts)) _scanCts = null;
            cts.Dispose();
        }
    }

    private async Task AnalyzeAsync()
    {
        if (_busy) return;
        if (!TryBuildScanOptions(out ScanOptions? options)) return;

        ClearPreview("Analisando arquivos permitidos...");
        SetBusy(true, scanning: true, "Analisando. Nenhum arquivo será alterado.");

        try
        {
            ScanResult result = await RunScanAsync(options!);
            ShowScan(result);
        }
        catch (OperationCanceledException)
        {
            ClearPreview("Análise cancelada.\n\nNenhuma exclusão foi realizada.");
            _statusLabel.Text = "Análise cancelada. Nenhum arquivo foi alterado.";
        }
        catch (Exception ex)
        {
            ClearPreview("Não foi possível concluir a análise.");
            _statusLabel.Text = $"Erro na análise: {ex.Message}";
        }
        finally
        {
            SetBusy(false, scanning: false, _statusLabel.Text);
        }
    }

    private void CancelScan()
    {
        if (!_scanning) return;
        _scanCts?.Cancel();
        _statusLabel.Text = "Cancelamento solicitado. Aguardando interrupção segura...";
    }

    // ============================================================
    // Envio para a Lixeira (lógica preservada)
    // ============================================================

    private async Task ApplyAsync()
    {
        if (_busy) return;

        if (_runningAsAdmin)
        {
            MessageBox.Show(this,
                "O LimpadorTurbo não permite envio para a Lixeira quando está executando como administrador.\n\n" +
                "Feche o aplicativo e abra normalmente.",
                "Execução não permitida", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_manifest is null)
        {
            MessageBox.Show(this,
                "O histórico de exclusões não está disponível.\n\n" +
                "A operação foi bloqueada para preservar a segurança.",
                "Histórico indisponível", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        List<ScanCandidate> selectedBeforeScan = GetSelectedCleanCandidates();
        if (selectedBeforeScan.Count == 0)
        {
            MessageBox.Show(this, "Marque pelo menos um arquivo na prévia.",
                "Nenhum arquivo selecionado", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!TryBuildScanOptions(out ScanOptions? options)) return;

        var selectedPaths = new HashSet<string>(
            selectedBeforeScan.Select(candidate => candidate.FullPath),
            StringComparer.OrdinalIgnoreCase);

        // Reanálise obrigatória para evitar usar uma prévia antiga.
        SetBusy(true, scanning: true, "Revalidando a seleção antes de enviar para a Lixeira...");

        ScanResult freshScan;
        try
        {
            freshScan = await RunScanAsync(options!);
        }
        catch (OperationCanceledException)
        {
            ClearPreview("Revalidação cancelada.\n\nNenhum arquivo foi enviado.");
            _statusLabel.Text = "Operação cancelada antes da exclusão.";
            SetBusy(false, scanning: false, _statusLabel.Text);
            return;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Falha na revalidação: {ex.Message}";
            SetBusy(false, scanning: false, _statusLabel.Text);
            return;
        }

        List<ScanCandidate> confirmedSelection = freshScan.Candidates
            .Where(candidate => selectedPaths.Contains(candidate.FullPath))
            .ToList();

        ShowScan(freshScan, selectedPaths);
        SetBusy(false, scanning: false, _statusLabel.Text);

        if (confirmedSelection.Count == 0)
        {
            MessageBox.Show(this,
                "Nenhum dos arquivos selecionados continuou elegível após a revalidação.\n\n" +
                "Faça uma nova análise.",
                "Nada a enviar", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        long selectedBytes = confirmedSelection.Sum(candidate => candidate.SizeBytes);
        string unit = SelectedUnit;

        DialogResult confirmation = MessageBox.Show(this,
            $"UNIDADE: {unit}\n\n" +
            $"ARQUIVOS: {confirmedSelection.Count:N0}\n" +
            $"TAMANHO TOTAL: {FormatBytes(selectedBytes)}\n\n" +
            "Os arquivos selecionados serão movidos para a Lixeira do Windows.\n\n" +
            "A Lixeira não será esvaziada e esta operação não representa exclusão permanente.\n\n" +
            "Deseja continuar?",
            "Confirmar envio para a Lixeira",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirmation != DialogResult.Yes)
        {
            _statusLabel.Text = "Operação cancelada. Nada foi enviado para a Lixeira.";
            return;
        }

        SetBusy(true, scanning: false, "Enviando arquivos para a Lixeira...");

        try
        {
            string logPath = Path.Combine(
                LogDirectory(),
                $"limpador-{DateTime.Now:yyyyMMdd-HHmmss}.log");

            DeletionManifest manifest = _manifest;

            ApplyResult result = await Task.Run(() =>
            {
                var deleter = new Deleter(
                    _guard,
                    new WindowsRecycleBin(),
                    new WindowsRecyclePolicy(),
                    manifest: manifest);

                return deleter.Apply(confirmedSelection, logPath, DateTime.UtcNow);
            });

            int skipped = result.Outcomes.Count(outcome => !outcome.Recycled);

            string summary =
                $"Movidos pra Lixeira: {result.RecycledCount:N0} arquivo(s), " +
                $"{FormatBytes(result.RecycledBytes)}.";

            if (skipped > 0) summary += $"\n\nNão enviados: {skipped:N0}.";
            if (result.Refused) summary += $"\n\nOperação interrompida: {result.RefusalReason}";
            summary += $"\n\nLog: {logPath}";

            _statusLabel.Text =
                $"Movidos pra Lixeira: {result.RecycledCount:N0} · " +
                $"{FormatBytes(result.RecycledBytes)}";

            MessageBox.Show(this, summary, "Resultado da operação", MessageBoxButtons.OK,
                result.Refused ? MessageBoxIcon.Warning : MessageBoxIcon.Information);

            _restoreLoaded = false;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Erro ao enviar para a Lixeira: {ex.Message}";
            MessageBox.Show(this, ex.Message, "Erro na operação", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false, scanning: false, _statusLabel.Text);
        }

        // A prévia antiga não é mantida após uma operação destrutiva.
        await AnalyzeAsync();
    }

    // ============================================================
    // Restauração (lógica preservada)
    // ============================================================

    private async Task RefreshRestoreAsync()
    {
        if (_busy) return;

        if (_restorer is null)
        {
            _restoreGrid.Rows.Clear();
            _restoreGrid.Visible = false;
            _restoreEmptyLabel.Visible = true;
            _restoreEmptyLabel.Text = "O histórico de restauração não está disponível.\n\n" +
                                      (_manifestError ?? "Não foi possível abrir o manifesto.");
            _statusLabel.Text = "Não foi possível consultar o histórico.";
            return;
        }

        SetBusy(true, scanning: false, "Consultando o histórico e a Lixeira do Windows...");

        try
        {
            IReadOnlyList<RestorableItem> items =
                await Task.Run(() => _restorer.ListRestorableItems());

            ShowRestoreItems(items);
            _restoreLoaded = true;

            int available = items.Count(item => item.IsAvailable);
            int unavailable = items.Count - available;

            _statusLabel.Text =
                $"Histórico: {items.Count:N0} · disponíveis: {available:N0} · indisponíveis: {unavailable:N0}";
        }
        catch (Exception ex)
        {
            _restoreGrid.Rows.Clear();
            _restoreGrid.Visible = false;
            _restoreEmptyLabel.Visible = true;
            _restoreEmptyLabel.Text = $"Falha ao consultar o histórico.\n\n{ex.Message}";
            _statusLabel.Text = $"Erro na restauração: {ex.Message}";
        }
        finally
        {
            SetBusy(false, scanning: false, _statusLabel.Text);
        }
    }

    private void ShowRestoreItems(IReadOnlyList<RestorableItem> items)
    {
        _restoreGrid.Rows.Clear();

        foreach (RestorableItem item in items)
        {
            DeletionManifestEntry entry = item.Entry;
            int rowIndex = _restoreGrid.Rows.Add(
                false,
                FormatBytes(entry.SizeBytes),
                entry.DeletedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                item.IsAvailable ? "Disponível" : "Indisponível",
                entry.OriginalPath);

            DataGridViewRow row = _restoreGrid.Rows[rowIndex];
            row.Tag = item;
            row.Cells["path"].ToolTipText = entry.OriginalPath;
            row.Cells["availability"].ToolTipText = item.Detail;
            row.Cells["pick"].ReadOnly = !item.IsAvailable;

            if (!item.IsAvailable)
                row.DefaultCellStyle.ForeColor = MutedColor;
        }

        _restoreGrid.Visible = items.Count > 0;
        _restoreEmptyLabel.Visible = items.Count == 0;
        _restoreEmptyLabel.Text =
            "Nenhum arquivo do LimpadorTurbo aparece no histórico ativo.\n\n" +
            "Arquivos removidos da Lixeira externamente não são apagados do histórico.";

        UpdateActionButtons();
    }

    private List<string> GetSelectedRestoreIds()
    {
        var ids = new List<string>();

        foreach (DataGridViewRow row in _restoreGrid.Rows)
        {
            bool selected = Convert.ToBoolean(row.Cells["pick"].Value ?? false);
            if (!selected) continue;
            if (row.Tag is RestorableItem item && item.IsAvailable)
                ids.Add(item.Entry.Id);
        }

        return ids;
    }

    private async Task RestoreSelectedAsync()
    {
        if (_busy) return;
        if (_restorer is null) return;

        List<string> ids = GetSelectedRestoreIds();
        if (ids.Count == 0)
        {
            MessageBox.Show(this, "Selecione pelo menos um item disponível.",
                "Nenhum item selecionado", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        DialogResult confirmation = MessageBox.Show(this,
            $"Restaurar {ids.Count:N0} item(ns) para seus caminhos originais?\n\n" +
            "Arquivos já existentes nunca serão sobrescritos.\n" +
            "Itens indisponíveis não podem ser restaurados.",
            "Confirmar restauração",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);

        if (confirmation != DialogResult.Yes) return;

        SetBusy(true, scanning: false, "Restaurando itens selecionados...");

        IReadOnlyList<RestoreOutcome> outcomes;
        try
        {
            Restorer restorer = _restorer;
            outcomes = await Task.Run(() => restorer.RestoreSelected(ids, DateTime.UtcNow));

            int restored = outcomes.Count(outcome => outcome.Status == RestoreStatus.Restored);
            int failed = outcomes.Count - restored;

            _statusLabel.Text = $"Restaurados: {restored:N0} · não concluídos: {failed:N0}";
            _restoreLoaded = false;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Erro durante a restauração: {ex.Message}";
            MessageBox.Show(this, ex.Message, "Erro na restauração", MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetBusy(false, scanning: false, _statusLabel.Text);
            return;
        }
        finally
        {
            SetBusy(false, scanning: false, _statusLabel.Text);
        }

        // Reporta individualmente antes de atualizar a lista ativa.
        // Itens restaurados saem do manifesto ativo.
        string report = FormatRestoreReport(outcomes);

        MessageBox.Show(this, report, "Resultado da restauração", MessageBoxButtons.OK,
            outcomes.All(outcome => outcome.Status == RestoreStatus.Restored)
                ? MessageBoxIcon.Information
                : MessageBoxIcon.Warning);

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

        if (outcomes.Count > 12)
        {
            lines.Add("");
            lines.Add($"Mais {outcomes.Count - 12:N0} resultado(s) não exibidos nesta janela.");
        }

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

    // ============================================================
    // Estado geral da interface (lógica preservada)
    // ============================================================

    private void UpdateActionButtons()
    {
        bool canScan = !_busy && HasSafeTargetsForSelection();
        _analyzeButton.Enabled = canScan;

        _applyButton.Enabled =
            !_busy &&
            !_runningAsAdmin &&
            _manifest is not null &&
            _lastScan is not null &&
            HasSafeTargetsForSelection() &&
            GetSelectedCleanCandidates().Count > 0;

        _restoreButton.Enabled =
            !_busy &&
            _restorer is not null &&
            GetSelectedRestoreIds().Count > 0;

        _restoreRefreshButton.Enabled = !_busy && _restorer is not null;
    }

    private void SetBusy(bool busy, bool scanning, string status)
    {
        _busy = busy;
        _scanning = scanning;

        _unitCombo.Enabled = !busy;
        _ageCombo.Enabled = !busy;
        _tempCheck.Enabled = !busy;
        _crashCheck.Enabled = !busy;
        _cleanGrid.Enabled = !busy;
        _restoreGrid.Enabled = !busy;
        _cleanNavButton.Enabled = !busy;
        _restoreNavButton.Enabled = !busy;
        _logsButton.Enabled = !busy;

        _cancelButton.Visible = busy && scanning;
        _cancelButton.Enabled = busy && scanning;
        _progressBar.Visible = busy && scanning;
        _progressBar.Style = scanning ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;

        UseWaitCursor = busy;
        if (!string.IsNullOrWhiteSpace(status)) _statusLabel.Text = status;
        UpdateActionButtons();

        if (!busy) _progressBar.Value = 0;
    }

    private void SelectPage(bool restore)
    {
        if (_busy) return;

        _cleanPage.Visible = !restore;
        _restorePage.Visible = restore;

        if (restore) _restorePage.BringToFront();
        else _cleanPage.BringToFront();

        UpdateNavigationStyles(restore);
    }

    private void UpdateNavigationStyles(bool restore)
    {
        StyleNavState(_cleanNavButton, !restore);
        StyleNavState(_restoreNavButton, restore);
    }

    private static void StyleNavState(PremiumButton button, bool selected)
    {
        button.NavigationSelected = selected;
        button.Invalidate();
    }

    // ============================================================
    // Logs
    // ============================================================

    private static string LogDirectory()
    {
        string localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("LocalApplicationData indisponível.");

        return Path.Combine(localAppData, "LimpadorTurbo", "logs");
    }

    private void OpenLogs()
    {
        try
        {
            string directory = LogDirectory();
            Directory.CreateDirectory(directory);

            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Não foi possível abrir a pasta de logs.\n\n{ex.Message}",
                "LimpadorTurbo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ============================================================
    // Utilitários visuais
    // ============================================================

    private PremiumCard CreateCard()
    {
        return new PremiumCard
        {
            BackColor = BackgroundColor,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            Radius = 15
        };
    }

    private Label MakeLabel(string text, float size, Color color, FontStyle style = FontStyle.Regular)
    {
        return new Label
        {
            AutoSize = true,
            Text = text,
            ForeColor = color,
            BackColor = Color.Transparent,
            Font = CreateFont(size, style),
            UseMnemonic = false
        };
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
            if (installed.Contains("Segoe UI Variable Text", StringComparer.OrdinalIgnoreCase))
                return "Segoe UI Variable Text";
            if (installed.Contains("Segoe UI", StringComparer.OrdinalIgnoreCase))
                return "Segoe UI";
        }
        catch { }

        return "Segoe UI";
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = Math.Max(0, bytes);
        int unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{(long)value:N0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }

    private sealed record DriveChoice(string Root, string Display)
    {
        public override string ToString() => Display;
    }

    // ============================================================
    // DWM: título escuro e cantos da janela mantidos
    // ============================================================

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        if (!OperatingSystem.IsWindows()) return;

        try
        {
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20
            int darkMode = 1;
            DwmSetWindowAttribute(Handle, 20, ref darkMode, sizeof(int));

            // DWMWA_WINDOW_CORNER_PREFERENCE = 33; DWMWCP_ROUND = 2
            int cornerPreference = 2;
            DwmSetWindowAttribute(Handle, 33, ref cornerPreference, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int attributeValue,
        int attributeSize);

    // ============================================================
    // Ciclo de vida
    // ============================================================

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
            base.Dispose(true);

            foreach (Font font in _ownedFonts)
                font.Dispose();

            _ownedFonts.Clear();
            return;
        }

        base.Dispose(disposing);
    }
}

// ============================================================================
// Controles de apresentação — todos locais ao MainForm, sem dependências externas
// ============================================================================

internal enum UiIcon
{
    None,
    Clean,
    Restore,
    Search,
    Trash,
    Refresh,
    Cancel,
    Folder,
    Drive,
    Clock,
    Temp,
    Crash,
    History
}

internal static class UiDrawing
{
    public static int Scale(Control control, int value)
    {
        float scale = Math.Max(1f, control.DeviceDpi / 96f);
        return Math.Max(1, (int)Math.Round(value * scale));
    }

    public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();

        if (bounds.Width <= 0 || bounds.Height <= 0)
            return path;

        float r = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f);
        float d = r * 2f;

        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        return path;
    }

    public static void DrawIcon(Graphics graphics, UiIcon icon, Rectangle bounds, Color color, float scale = 1f)
    {
        if (icon == UiIcon.None || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        GraphicsState state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float side = Math.Min(bounds.Width, bounds.Height);
        float unit = side / 24f;
        float x = bounds.X + (bounds.Width - 24f * unit) / 2f;
        float y = bounds.Y + (bounds.Height - 24f * unit) / 2f;

        graphics.TranslateTransform(x, y);
        graphics.ScaleTransform(unit, unit);

        using var pen = new Pen(color, 1.8f / Math.Max(0.65f, scale / Math.Max(0.01f, unit)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        using var fill = new SolidBrush(color);

        switch (icon)
        {
            case UiIcon.Search:
                graphics.DrawEllipse(pen, 3.2f, 3.2f, 12.5f, 12.5f);
                graphics.DrawLine(pen, 13f, 13f, 21f, 21f);
                break;

            case UiIcon.Trash:
                graphics.DrawLine(pen, 4f, 6f, 20f, 6f);
                graphics.DrawLine(pen, 9f, 3.5f, 15f, 3.5f);
                graphics.DrawLine(pen, 6f, 8.5f, 7.2f, 20f);
                graphics.DrawLine(pen, 18f, 8.5f, 16.8f, 20f);
                graphics.DrawLine(pen, 7.2f, 20f, 16.8f, 20f);
                graphics.DrawLine(pen, 10f, 10f, 10.5f, 17f);
                graphics.DrawLine(pen, 14f, 10f, 13.5f, 17f);
                break;

            case UiIcon.Refresh:
                graphics.DrawArc(pen, 3f, 3f, 17f, 17f, 35, 235);
                graphics.DrawLine(pen, 17f, 3.5f, 20.5f, 4f);
                graphics.DrawLine(pen, 20.5f, 4f, 20f, 7.5f);
                graphics.DrawLine(pen, 7f, 20.5f, 3.5f, 20f);
                graphics.DrawLine(pen, 3.5f, 20f, 4f, 16.5f);
                break;

            case UiIcon.Cancel:
                graphics.DrawLine(pen, 5f, 5f, 19f, 19f);
                graphics.DrawLine(pen, 19f, 5f, 5f, 19f);
                break;

            case UiIcon.Folder:
                graphics.DrawPath(pen, FolderPath());
                break;

            case UiIcon.Drive:
                using (GraphicsPath drivePath = RoundedRectangle(new RectangleF(2.8f, 5.2f, 18.4f, 13.8f), 2f))
                    graphics.DrawPath(pen, drivePath);
                graphics.DrawLine(pen, 3.5f, 14.2f, 20.5f, 14.2f);
                graphics.FillEllipse(fill, 16.2f, 16.2f, 1.6f, 1.6f);
                graphics.FillEllipse(fill, 19f, 16.2f, 1.6f, 1.6f);
                break;

            case UiIcon.Clock:
                graphics.DrawEllipse(pen, 3f, 3f, 18f, 18f);
                graphics.DrawLine(pen, 12f, 6.5f, 12f, 12f);
                graphics.DrawLine(pen, 12f, 12f, 16.2f, 14.5f);
                break;

            case UiIcon.Temp:
                graphics.DrawPath(pen, DocumentPath());
                graphics.DrawLine(pen, 8f, 12f, 16f, 12f);
                graphics.DrawLine(pen, 8f, 15.5f, 15f, 15.5f);
                graphics.DrawLine(pen, 8f, 19f, 13f, 19f);
                break;

            case UiIcon.Crash:
                graphics.DrawPath(pen, DocumentPath());
                graphics.DrawLines(pen, new[]
                {
                    new PointF(13.5f, 7.5f),
                    new PointF(10f, 13f),
                    new PointF(13f, 13f),
                    new PointF(10.5f, 18f),
                    new PointF(16f, 11.5f),
                    new PointF(13f, 11.5f)
                });
                break;

            case UiIcon.History:
                graphics.DrawArc(pen, 5f, 4f, 16f, 16f, 210, 300);
                graphics.DrawLine(pen, 4f, 5f, 4f, 10f);
                graphics.DrawLine(pen, 4f, 5f, 9f, 5f);
                graphics.DrawLine(pen, 12f, 8f, 12f, 12f);
                graphics.DrawLine(pen, 12f, 12f, 16f, 14f);
                break;

            case UiIcon.Restore:
                graphics.DrawArc(pen, 5f, 4f, 16f, 16f, 210, 300);
                graphics.DrawLine(pen, 4f, 5f, 4f, 10f);
                graphics.DrawLine(pen, 4f, 5f, 9f, 5f);
                graphics.DrawLine(pen, 12f, 8f, 12f, 15.5f);
                graphics.DrawLine(pen, 8.5f, 12f, 12f, 15.5f);
                graphics.DrawLine(pen, 15.5f, 12f, 12f, 15.5f);
                break;

            case UiIcon.Clean:
                graphics.DrawPath(pen, DocumentPath());
                graphics.DrawLine(pen, 8f, 12f, 16f, 12f);
                graphics.DrawLine(pen, 8f, 15.5f, 16f, 15.5f);
                graphics.DrawLine(pen, 8f, 19f, 13f, 19f);
                break;
        }

        graphics.Restore(state);
    }

    private static GraphicsPath DocumentPath()
    {
        var path = new GraphicsPath();
        path.AddLines(new[]
        {
            new PointF(6f, 2.8f),
            new PointF(14.5f, 2.8f),
            new PointF(19f, 7.3f),
            new PointF(19f, 21f),
            new PointF(6f, 21f),
            new PointF(6f, 2.8f)
        });
        path.AddLine(14.5f, 2.8f, 14.5f, 7.3f);
        path.AddLine(14.5f, 7.3f, 19f, 7.3f);
        return path;
    }

    private static GraphicsPath FolderPath()
    {
        var path = new GraphicsPath();
        path.AddLines(new[]
        {
            new PointF(2.5f, 6f),
            new PointF(9.2f, 6f),
            new PointF(11.3f, 8.5f),
            new PointF(21.5f, 8.5f),
            new PointF(20f, 19f),
            new PointF(4f, 19f),
            new PointF(2.5f, 6f)
        });
        path.CloseFigure();
        return path;
    }
}

internal sealed class PremiumCard : Panel
{
    public int Radius { get; set; } = 15;

    public PremiumCard()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);

        BackColor = UiPalette.Background;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? UiPalette.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        int inset = UiDrawing.Scale(this, 6);
        RectangleF bounds = new(
            inset,
            inset,
            Math.Max(1, Width - inset * 2 - 1),
            Math.Max(1, Height - inset * 2 - 1));

        float radius = UiDrawing.Scale(this, Radius);

        // Sombra suave em camadas, sem timer nem animação contínua.
        for (int layer = 5; layer >= 1; layer--)
        {
            int alpha = 3 + (6 - layer) * 2;
            using var shadowBrush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
            using GraphicsPath shadowPath = UiDrawing.RoundedRectangle(
                new RectangleF(bounds.X, bounds.Y + UiDrawing.Scale(this, layer), bounds.Width, bounds.Height),
                radius);
            e.Graphics.FillPath(shadowBrush, shadowPath);
        }

        using (var brush = new LinearGradientBrush(
                   bounds,
                   UiPalette.CardTop,
                   UiPalette.Card,
                   LinearGradientMode.Vertical))
        using (GraphicsPath path = UiDrawing.RoundedRectangle(bounds, radius))
        {
            e.Graphics.FillPath(brush, path);
        }

        using var border = new Pen(UiPalette.Border, 1f);
        using GraphicsPath borderPath = UiDrawing.RoundedRectangle(bounds, radius);
        e.Graphics.DrawPath(border, borderPath);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
    }
}

internal sealed class RoundedSurfacePanel : Panel
{
    private readonly int _radius = 10;

    public RoundedSurfacePanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? UiPalette.Card);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        RectangleF bounds = new(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var brush = new SolidBrush(UiPalette.Surface);
        using var path = UiDrawing.RoundedRectangle(bounds, UiDrawing.Scale(this, _radius));
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(UiPalette.BorderSoft, 1f);
        using var path = UiDrawing.RoundedRectangle(
            new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
            UiDrawing.Scale(this, _radius));
        e.Graphics.DrawPath(pen, path);
    }
}

internal sealed class PremiumButton : Button
{
    private bool _hot;
    private bool _pressed;

    public bool IsPrimary { get; set; }
    public bool NavigationStyle { get; set; }
    public bool NavigationSelected { get; set; }
    public UiIcon Icon { get; set; }

    public PremiumButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        TabStop = true;
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        pevent.Graphics.Clear(Parent?.BackColor ?? UiPalette.Background);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Parent?.BackColor ?? UiPalette.Background);

        float scale = DeviceDpi / 96f;
        int shadow = UiDrawing.Scale(this, 3);
        float radius = UiDrawing.Scale(this, NavigationStyle ? 11 : 10);

        RectangleF bounds = new(
            UiDrawing.Scale(this, 1),
            UiDrawing.Scale(this, NavigationStyle ? 1 : 2),
            Width - UiDrawing.Scale(this, 2),
            Height - UiDrawing.Scale(this, NavigationStyle ? 2 : 5));

        if (!NavigationStyle && Enabled && !_pressed)
        {
            using var shadowBrush = new SolidBrush(Color.FromArgb(18, 0, 0, 0));
            using GraphicsPath shadowPath = UiDrawing.RoundedRectangle(
                new RectangleF(bounds.X, bounds.Y + shadow, bounds.Width, bounds.Height), radius);
            g.FillPath(shadowBrush, shadowPath);
        }

        Color top;
        Color bottom;
        Color border;

        if (!Enabled)
        {
            top = bottom = NavigationStyle ? UiPalette.Background : UiPalette.Disabled;
            border = UiPalette.DisabledBorder;
        }
        else if (NavigationStyle)
        {
            top = NavigationSelected ? UiPalette.NavSelected : UiPalette.Background;
            bottom = NavigationSelected ? UiPalette.NavSelectedBottom : UiPalette.Background;
            border = NavigationSelected ? UiPalette.AccentDim : Color.Transparent;
        }
        else if (IsPrimary)
        {
            top = _pressed ? UiPalette.AccentPressed : (_hot ? UiPalette.AccentHover : UiPalette.AccentLight);
            bottom = _pressed ? UiPalette.AccentPressed : UiPalette.Accent;
            border = UiPalette.AccentBorder;
        }
        else
        {
            top = _pressed ? UiPalette.ControlPressed : (_hot ? UiPalette.ControlHover : UiPalette.Control);
            bottom = _pressed ? UiPalette.ControlPressed : UiPalette.Surface;
            border = _hot ? UiPalette.BorderBright : UiPalette.Border;
        }

        using (var brush = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical))
        using (GraphicsPath path = UiDrawing.RoundedRectangle(bounds, radius))
        {
            g.FillPath(brush, path);
            if (border.A > 0)
            {
                using var borderPen = new Pen(border, 1f);
                g.DrawPath(borderPen, path);
            }
        }

        if (NavigationStyle && NavigationSelected)
        {
            using var activeBrush = new SolidBrush(UiPalette.Accent);
            Rectangle active = new(
                (int)bounds.X + UiDrawing.Scale(this, 16),
                (int)bounds.Bottom - UiDrawing.Scale(this, 3),
                Math.Max(UiDrawing.Scale(this, 22), Width - UiDrawing.Scale(this, 32)),
                UiDrawing.Scale(this, 2));
            g.FillRectangle(activeBrush, active);
        }

        Color foreground = !Enabled
            ? UiPalette.DisabledText
            : NavigationStyle
                ? (NavigationSelected ? UiPalette.AccentLight : UiPalette.Muted)
                : IsPrimary
                    ? UiPalette.PrimaryText
                    : UiPalette.Text;

        int iconSize = UiDrawing.Scale(this, 17);
        int iconGap = string.IsNullOrEmpty(Text) ? 0 : UiDrawing.Scale(this, 9);
        Size textSize = TextRenderer.MeasureText(
            Text,
            Font,
            new Size(Math.Max(20, Width), Height),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        int combinedWidth = textSize.Width + (Icon == UiIcon.None ? 0 : iconSize + iconGap);
        int startX = Math.Max(UiDrawing.Scale(this, 10), (Width - combinedWidth) / 2);
        int centerY = Height / 2;

        if (Icon != UiIcon.None)
        {
            Rectangle iconBounds = new(
                startX,
                centerY - iconSize / 2,
                iconSize,
                iconSize);
            UiDrawing.DrawIcon(g, Icon, iconBounds, foreground, scale);
            startX += iconSize + iconGap;
        }

        Rectangle textBounds = new(
            startX,
            0,
            Math.Max(0, Width - startX - UiDrawing.Scale(this, 8)),
            Height);

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            textBounds,
            foreground,
            TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPadding);

        if (Focused && ShowFocusCues && Enabled)
        {
            Rectangle focus = Rectangle.Inflate(Rectangle.Round(bounds), -UiDrawing.Scale(this, 5), -UiDrawing.Scale(this, 5));
            ControlPaint.DrawFocusRectangle(g, focus, foreground, Color.Transparent);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hot = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
            _pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }
}

internal sealed class PremiumCheckBox : Control
{
    private bool _checked;
    private bool _hot;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;

            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public PremiumCheckBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.Selectable,
            true);

        AutoSize = false;
        BackColor = Color.Transparent;
        TabStop = true;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        if (BackColor == Color.Transparent)
            base.OnPaintBackground(pevent);
        else
            pevent.Graphics.Clear(BackColor);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int box = UiDrawing.Scale(this, 17);
        int x = UiDrawing.Scale(this, 2);
        int y = (Height - box) / 2;
        RectangleF bounds = new(x, y, box, box);
        float radius = UiDrawing.Scale(this, 4);

        if (!Enabled)
        {
            using var disabledFill = new SolidBrush(UiPalette.Disabled);
            using var disabledPath = UiDrawing.RoundedRectangle(bounds, radius);
            g.FillPath(disabledFill, disabledPath);
            using var disabledPen = new Pen(UiPalette.DisabledBorder, 1f);
            g.DrawPath(disabledPen, disabledPath);
        }
        else if (Checked)
        {
            using var fill = new LinearGradientBrush(bounds, UiPalette.AccentLight, UiPalette.Accent, LinearGradientMode.Vertical);
            using var path = UiDrawing.RoundedRectangle(bounds, radius);
            g.FillPath(fill, path);
            using var border = new Pen(UiPalette.AccentBorder, 1f);
            g.DrawPath(border, path);

            using var checkPen = new Pen(Color.White, Math.Max(1.7f, 2f * DeviceDpi / 96f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            float left = x + box * 0.23f;
            float top = y + box * 0.52f;
            g.DrawLines(checkPen, new[]
            {
                new PointF(left, top),
                new PointF(left + box * 0.18f, top + box * 0.18f),
                new PointF(left + box * 0.54f, top - box * 0.22f)
            });
        }
        else
        {
            using var fill = new SolidBrush(UiPalette.Input);
            using var path = UiDrawing.RoundedRectangle(bounds, radius);
            g.FillPath(fill, path);
            using var border = new Pen(_hot ? UiPalette.Accent : UiPalette.BorderBright, 1.35f);
            g.DrawPath(border, path);
        }

        Color textColor = Enabled ? UiPalette.Text : UiPalette.DisabledText;
        Rectangle textBounds = new(
            x + box + UiDrawing.Scale(this, 10),
            0,
            Math.Max(0, Width - x - box - UiDrawing.Scale(this, 10)),
            Height);

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            textBounds,
            textColor,
            TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPadding);

        if (Focused && ShowFocusCues && Enabled)
        {
            Rectangle focus = Rectangle.Inflate(textBounds, -2, -3);
            ControlPaint.DrawFocusRectangle(g, focus, textColor, Color.Transparent);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hot = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled && e.Button == MouseButtons.Left)
        {
            Focus();
            Checked = !Checked;
        }

        base.OnMouseDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && e.KeyCode == Keys.Space)
        {
            Checked = !Checked;
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }
}

internal sealed class PremiumComboBox : Control
{
    private readonly List<object> _items = new();
    private int _selectedIndex = -1;
    private bool _hot;
    private bool _pressed;
    private ToolStripDropDown? _popup;

    public List<object> Items => _items;
    public UiIcon LeadingIcon { get; set; } = UiIcon.None;

    public event EventHandler? SelectedIndexChanged;

    public object? SelectedItem =>
        _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value < -1 || value >= _items.Count)
                throw new ArgumentOutOfRangeException(nameof(value));

            if (_selectedIndex == value)
                return;

            _selectedIndex = value;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public PremiumComboBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);

        BackColor = UiPalette.Input;
        ForeColor = UiPalette.Text;
        Size = new Size(220, 42);
        TabStop = true;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        pevent.Graphics.Clear(Parent?.BackColor ?? UiPalette.Card);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? UiPalette.Card);

        RectangleF bounds = new(0.5f, 1.5f, Width - 1f, Height - 4f);
        float radius = UiDrawing.Scale(this, 9);

        Color top = !Enabled
            ? UiPalette.Disabled
            : _pressed ? UiPalette.ControlPressed
            : _hot ? UiPalette.ControlHover
            : UiPalette.Input;

        using (var brush = new LinearGradientBrush(bounds, top, UiPalette.Input, LinearGradientMode.Vertical))
        using (GraphicsPath path = UiDrawing.RoundedRectangle(bounds, radius))
        {
            g.FillPath(brush, path);
            using var pen = new Pen(_hot && Enabled ? UiPalette.BorderBright : UiPalette.Border, 1f);
            g.DrawPath(pen, path);
        }

        int iconSize = UiDrawing.Scale(this, 17);
        int left = UiDrawing.Scale(this, 14);

        if (LeadingIcon != UiIcon.None)
        {
            UiDrawing.DrawIcon(g, LeadingIcon,
                new Rectangle(left, (Height - iconSize) / 2 - 1, iconSize, iconSize),
                Enabled ? UiPalette.Muted : UiPalette.DisabledText,
                DeviceDpi / 96f);
            left += iconSize + UiDrawing.Scale(this, 10);
        }

        string display = SelectedItem?.ToString() ?? string.Empty;
        Rectangle textBounds = new(
            left,
            0,
            Math.Max(0, Width - left - UiDrawing.Scale(this, 38)),
            Height - UiDrawing.Scale(this, 2));

        TextRenderer.DrawText(
            g,
            display,
            Font,
            textBounds,
            Enabled ? ForeColor : UiPalette.DisabledText,
            TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPadding);

        int arrowX = Width - UiDrawing.Scale(this, 23);
        int arrowY = Height / 2;
        using var arrowPen = new Pen(Enabled ? UiPalette.Muted : UiPalette.DisabledText, 1.7f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        g.DrawLines(arrowPen, new[]
        {
            new Point(arrowX - UiDrawing.Scale(this, 4), arrowY - UiDrawing.Scale(this, 2)),
            new Point(arrowX, arrowY + UiDrawing.Scale(this, 2)),
            new Point(arrowX + UiDrawing.Scale(this, 4), arrowY - UiDrawing.Scale(this, 2))
        });

        if (Focused && ShowFocusCues && Enabled)
        {
            using var focusPen = new Pen(UiPalette.AccentDim) { DashStyle = DashStyle.Dot };
            Rectangle focus = Rectangle.Inflate(Rectangle.Round(bounds), -UiDrawing.Scale(this, 5), -UiDrawing.Scale(this, 5));
            g.DrawRectangle(focusPen, focus);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hot = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            OpenDropDown();
        }

        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space or Keys.Down)
        {
            OpenDropDown();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Up && _selectedIndex > 0)
        {
            SelectedIndex--;
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    private void OpenDropDown()
    {
        if (!Enabled || _items.Count == 0 || _popup is not null)
            return;

        int itemHeight = UiDrawing.Scale(this, 34);
        int visibleItems = Math.Min(_items.Count, 8);

        var list = new ListBox
        {
            BorderStyle = BorderStyle.None,
            IntegralHeight = false,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = itemHeight,
            BackColor = UiPalette.Input,
            ForeColor = UiPalette.Text,
            Font = Font,
            HorizontalScrollbar = true,
            SelectionMode = SelectionMode.One,
            Dock = DockStyle.Fill
        };

        foreach (object item in _items)
            list.Items.Add(item);

        list.SelectedIndex = _selectedIndex;

        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;

            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color background = selected ? UiPalette.NavSelected : UiPalette.Input;
            Color foreground = selected ? UiPalette.AccentLight : UiPalette.Text;

            using var brush = new SolidBrush(background);
            e.Graphics.FillRectangle(brush, e.Bounds);

            TextRenderer.DrawText(
                e.Graphics,
                list.Items[e.Index]?.ToString() ?? string.Empty,
                list.Font,
                Rectangle.Inflate(e.Bounds, -UiDrawing.Scale(this, 12), 0),
                foreground,
                TextFormatFlags.Left |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis);
        };

        var popup = new ToolStripDropDown
        {
            AutoClose = true,
            BackColor = UiPalette.Input,
            Padding = new Padding(UiDrawing.Scale(this, 4)),
            Margin = Padding.Empty
        };

        var host = new ToolStripControlHost(list)
        {
            AutoSize = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            Size = new Size(Width, itemHeight * visibleItems)
        };

        popup.Items.Add(host);
        _popup = popup;

        list.Click += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
                SelectedIndex = list.SelectedIndex;
            popup.Close();
        };

        popup.Closed += (_, _) =>
        {
            _popup = null;
            Invalidate();
        };

        popup.Show(this, new Point(0, Height + UiDrawing.Scale(this, 3)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ToolStripDropDown? popup = _popup;
            _popup = null;
            popup?.Close();
            popup?.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class EmptyStatePanel : Control
{
    public UiIcon Icon { get; set; } = UiIcon.Search;

    public EmptyStatePanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        BackColor = UiPalette.Surface;
        ForeColor = UiPalette.Muted;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        pevent.Graphics.Clear(UiPalette.Surface);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(UiPalette.Surface);

        int iconSize = Math.Clamp(Height / 3, UiDrawing.Scale(this, 34), UiDrawing.Scale(this, 58));
        int centerX = Width / 2;
        int blockHeight = iconSize + UiDrawing.Scale(this, 19) + UiDrawing.Scale(this, 52);
        int iconY = Math.Max(UiDrawing.Scale(this, 10), (Height - blockHeight) / 2);

        Rectangle halo = new(
            centerX - UiDrawing.Scale(this, 42),
            iconY - UiDrawing.Scale(this, 12),
            UiDrawing.Scale(this, 84),
            UiDrawing.Scale(this, 84));

        using (var haloBrush = new SolidBrush(Color.FromArgb(16, UiPalette.Accent.R, UiPalette.Accent.G, UiPalette.Accent.B)))
            g.FillEllipse(haloBrush, halo);

        using (var circlePen = new Pen(Color.FromArgb(55, UiPalette.BorderBright), 1f))
            g.DrawEllipse(circlePen, halo);

        UiDrawing.DrawIcon(
            g,
            Icon,
            new Rectangle(centerX - iconSize / 2, iconY, iconSize, iconSize),
            Color.FromArgb(180, UiPalette.Muted),
            DeviceDpi / 96f);

        int textY = iconY + iconSize + UiDrawing.Scale(this, 19);
        Rectangle textBounds = new(
            UiDrawing.Scale(this, 30),
            textY,
            Math.Max(0, Width - UiDrawing.Scale(this, 60)),
            Math.Max(UiDrawing.Scale(this, 74), Height - textY - UiDrawing.Scale(this, 12)));

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            textBounds,
            ForeColor,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.Top |
            TextFormatFlags.WordBreak |
            TextFormatFlags.NoPadding);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        Invalidate();
        base.OnTextChanged(e);
    }

    protected override void OnForeColorChanged(EventArgs e)
    {
        Invalidate();
        base.OnForeColorChanged(e);
    }
}

internal sealed class TurboLogo : Control
{
    public TurboLogo()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        pevent.Graphics.Clear(Parent?.BackColor ?? UiPalette.Background);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? UiPalette.Background);

        RectangleF bounds = new(1, 1, Width - 3, Height - 4);
        using (GraphicsPath path = UiDrawing.RoundedRectangle(bounds, UiDrawing.Scale(this, 17)))
        using (var brush = new LinearGradientBrush(bounds, UiPalette.LogoTop, UiPalette.LogoBottom, LinearGradientMode.ForwardDiagonal))
        {
            g.FillPath(brush, path);
            using var border = new Pen(Color.FromArgb(95, UiPalette.Accent), 1f);
            g.DrawPath(border, path);
        }

        RectangleF glow = new(
            Width * 0.19f,
            Height * 0.12f,
            Width * 0.62f,
            Height * 0.75f);

        using (var glowBrush = new SolidBrush(Color.FromArgb(23, 112, 255, 190)))
            g.FillEllipse(glowBrush, glow);

        // Raio vetorial inclinado, marca visual própria do LimpadorTurbo.
        PointF[] bolt =
        {
            new(Width * 0.56f, Height * 0.15f),
            new(Width * 0.31f, Height * 0.56f),
            new(Width * 0.48f, Height * 0.56f),
            new(Width * 0.39f, Height * 0.85f),
            new(Width * 0.72f, Height * 0.42f),
            new(Width * 0.54f, Height * 0.42f)
        };

        using var boltPath = new GraphicsPath();
        boltPath.AddPolygon(bolt);
        using var boltBrush = new LinearGradientBrush(
            new RectangleF(Width * 0.25f, Height * 0.12f, Width * 0.55f, Height * 0.75f),
            Color.White,
            UiPalette.AccentLight,
            LinearGradientMode.Vertical);
        g.FillPath(boltBrush, boltPath);

        using var boltPen = new Pen(Color.FromArgb(150, Color.White), 0.7f);
        g.DrawPath(boltPen, boltPath);
    }
}

internal sealed class IconTile : Control
{
    public UiIcon Icon { get; set; }
    public Color Accent { get; set; } = UiPalette.Accent;

    public IconTile()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        pevent.Graphics.Clear(UiPalette.Card);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(UiPalette.Card);

        RectangleF bounds = new(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = UiDrawing.RoundedRectangle(bounds, UiDrawing.Scale(this, 12));
        using var brush = new LinearGradientBrush(
            bounds,
            Color.FromArgb(39, Accent),
            Color.FromArgb(13, Accent),
            LinearGradientMode.ForwardDiagonal);
        g.FillPath(brush, path);

        using var border = new Pen(Color.FromArgb(75, Accent), 1f);
        g.DrawPath(border, path);

        int size = Math.Min(UiDrawing.Scale(this, 25), Math.Min(Width, Height) - UiDrawing.Scale(this, 12));
        UiDrawing.DrawIcon(g, Icon,
            new Rectangle((Width - size) / 2, (Height - size) / 2, size, size),
            Accent,
            DeviceDpi / 96f);
    }
}

internal sealed class StatusDot : Control
{
    public Color Accent { get; set; } = UiPalette.Accent;
    public Color Surface { get; set; } = UiPalette.Background;

    public StatusDot()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer,
            true);
    }

    protected override void OnPaintBackground(PaintEventArgs pevent)
    {
        pevent.Graphics.Clear(Surface);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Surface);

        Rectangle bounds = new(
            1,
            1,
            Math.Max(1, Width - 3),
            Math.Max(1, Height - 3));

        using var glow = new SolidBrush(Color.FromArgb(42, Accent));
        e.Graphics.FillEllipse(glow, Rectangle.Inflate(bounds, 2, 2));

        using var fill = new SolidBrush(Accent);
        e.Graphics.FillEllipse(fill, bounds);
    }
}

internal sealed class PremiumCheckBoxColumn : DataGridViewCheckBoxColumn
{
    public PremiumCheckBoxColumn()
    {
        CellTemplate = new PremiumCheckBoxCell();
    }
}

internal sealed class PremiumCheckBoxCell : DataGridViewCheckBoxCell
{
    public override object Clone()
    {
        return base.Clone();
    }

    protected override void Paint(
        Graphics graphics,
        Rectangle clipBounds,
        Rectangle cellBounds,
        int rowIndex,
        DataGridViewElementStates cellState,
        object? value,
        object? formattedValue,
        string errorText,
        DataGridViewCellStyle cellStyle,
        DataGridViewAdvancedBorderStyle advancedBorderStyle,
        DataGridViewPaintParts paintParts)
    {
        DataGridViewPaintParts parts = paintParts & ~DataGridViewPaintParts.ContentForeground;
        base.Paint(
            graphics,
            clipBounds,
            cellBounds,
            rowIndex,
            cellState,
            value,
            formattedValue,
            errorText,
            cellStyle,
            advancedBorderStyle,
            parts);

        if ((paintParts & DataGridViewPaintParts.ContentForeground) == 0)
            return;

        bool isChecked = false;
        try
        {
            isChecked = Convert.ToBoolean(value ?? formattedValue ?? false);
        }
        catch { }

        bool enabled = DataGridView?.Enabled == true && !ReadOnly;
        int size = Math.Min(16, Math.Max(12, cellBounds.Height - 12));
        RectangleF box = new(
            cellBounds.X + (cellBounds.Width - size) / 2f,
            cellBounds.Y + (cellBounds.Height - size) / 2f,
            size,
            size);

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = UiDrawing.RoundedRectangle(box, 3.5f);

        if (isChecked)
        {
            using var fill = new LinearGradientBrush(box, UiPalette.AccentLight, UiPalette.Accent, LinearGradientMode.Vertical);
            graphics.FillPath(fill, path);
            using var border = new Pen(UiPalette.AccentBorder, 1f);
            graphics.DrawPath(border, path);

            using var check = new Pen(Color.White, 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            graphics.DrawLines(check, new[]
            {
                new PointF(box.X + size * 0.22f, box.Y + size * 0.52f),
                new PointF(box.X + size * 0.43f, box.Y + size * 0.71f),
                new PointF(box.X + size * 0.79f, box.Y + size * 0.29f)
            });
        }
        else
        {
            using var fill = new SolidBrush(enabled ? UiPalette.Input : UiPalette.Disabled);
            graphics.FillPath(fill, path);
            using var border = new Pen(enabled ? UiPalette.BorderBright : UiPalette.DisabledBorder, 1.2f);
            graphics.DrawPath(border, path);
        }
    }
}

internal static class UiPalette
{
    public static readonly Color Background = Color.FromArgb(8, 11, 16);
    public static readonly Color Surface = Color.FromArgb(13, 19, 27);
    public static readonly Color Card = Color.FromArgb(18, 27, 37);
    public static readonly Color CardTop = Color.FromArgb(23, 34, 46);
    public static readonly Color Input = Color.FromArgb(12, 19, 27);
    public static readonly Color Control = Color.FromArgb(24, 35, 47);
    public static readonly Color ControlHover = Color.FromArgb(34, 49, 63);
    public static readonly Color ControlPressed = Color.FromArgb(20, 31, 42);
    public static readonly Color Border = Color.FromArgb(43, 59, 75);
    public static readonly Color BorderSoft = Color.FromArgb(31, 44, 57);
    public static readonly Color BorderBright = Color.FromArgb(66, 86, 105);
    public static readonly Color Text = Color.FromArgb(235, 242, 248);
    public static readonly Color Muted = Color.FromArgb(139, 155, 171);
    public static readonly Color Accent = Color.FromArgb(62, 215, 161);
    public static readonly Color AccentLight = Color.FromArgb(104, 235, 186);
    public static readonly Color AccentHover = Color.FromArgb(120, 240, 196);
    public static readonly Color AccentPressed = Color.FromArgb(39, 173, 127);
    public static readonly Color AccentDim = Color.FromArgb(50, 124, 101);
    public static readonly Color AccentBorder = Color.FromArgb(104, 226, 181);
    public static readonly Color PrimaryText = Color.FromArgb(7, 28, 22);
    public static readonly Color NavSelected = Color.FromArgb(20, 47, 42);
    public static readonly Color NavSelectedBottom = Color.FromArgb(16, 39, 35);
    public static readonly Color Disabled = Color.FromArgb(24, 30, 38);
    public static readonly Color DisabledBorder = Color.FromArgb(43, 51, 61);
    public static readonly Color DisabledText = Color.FromArgb(93, 105, 118);
    public static readonly Color LogoTop = Color.FromArgb(28, 78, 68);
    public static readonly Color LogoBottom = Color.FromArgb(12, 31, 36);
}
