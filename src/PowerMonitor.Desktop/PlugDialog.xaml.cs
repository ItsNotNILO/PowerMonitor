using System.Windows;
using System.Windows.Controls;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>Cadastra ou edita uma tomada inteligente, com o nome escolhido pelo usuário.</summary>
public partial class PlugDialog : Window
{
    private readonly PlugConfig? _existing;
    private readonly IReadOnlyList<string> _otherNames;
    private readonly bool _ready;
    private CancellationTokenSource? _cts;

    public PlugDialog(PlugConfig? existing, IReadOnlyList<string> otherNames, string suggestedName)
    {
        InitializeComponent();
        _existing = existing;
        _otherNames = otherNames;

        NameBox.Text = existing?.Name ?? suggestedName;
        HostBox.Text = existing?.Host ?? "";
        var isHa = existing?.Type == "homeassistant";
        TokenBox.Password = isHa ? existing?.Token ?? "" : "";
        EntityBox.Text = isHa ? existing?.Entity ?? "" : "";
        if (existing?.Type == "tapo")
        {
            TapoEmailBox.Text = existing.Entity ?? "";
            TapoPasswordBox.Password = existing.Token ?? "";
            LegacyCheck.IsChecked = existing.AllowLegacyProtocol;
        }
        SelectType(existing?.Type ?? "shelly");
        SelectRole(existing?.Role ?? PlugRoles.Pc);
        _ready = true;
        UpdateType();
    }

    /// <summary>A tomada pronta, depois de Salvar.</summary>
    public PlugConfig? Result { get; private set; }

    private string SelectedType => (TypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "shelly";

    private void SelectType(string type)
    {
        TypeBox.SelectedIndex = 0;
        for (var i = 0; i < TypeBox.Items.Count; i++)
        {
            if (TypeBox.Items[i] is ComboBoxItem { Tag: string tag } && tag == type) TypeBox.SelectedIndex = i;
        }
    }

    private string SelectedRole => (RoleBox.SelectedItem as ComboBoxItem)?.Tag as string ?? PlugRoles.Pc;

    private void SelectRole(string role)
    {
        var wanted = PlugRoles.Normalize(role);
        RoleBox.SelectedIndex = 0;
        for (var i = 0; i < RoleBox.Items.Count; i++)
        {
            if (RoleBox.Items[i] is ComboBoxItem { Tag: string tag } && tag == wanted) RoleBox.SelectedIndex = i;
        }
    }

    private void UpdateType()
    {
        if (!_ready) return;
        var type = SelectedType;
        HaPanel.Visibility = type == "homeassistant" ? Visibility.Visible : Visibility.Collapsed;
        TapoPanel.Visibility = type == "tapo" ? Visibility.Visible : Visibility.Collapsed;
        DetectButton.IsEnabled = CanDetect(type);

        if (type == "homeassistant")
        {
            HostLabel.Text = "Endereço do Home Assistant";
            HostHint.Text = "Exemplo: https://192.168.1.10:8123. Com http:// o token vai sem criptografia na rede local — use https:// sempre que o Home Assistant tiver certificado. Prefira o número IP ao nome.";
        }
        else if (type == "tapo")
        {
            HostLabel.Text = "Endereço IP da tomada";
            HostHint.Text = "Exemplo: 192.168.1.50 — só o IP da rede de casa, sem porta e sem nome. No app Tapo: toque na tomada, Configurações (engrenagem), Informações do dispositivo. Reserve esse IP no roteador para ele não mudar.";
        }
        else
        {
            HostLabel.Text = "Endereço IP da tomada";
            HostHint.Text = "Exemplo: 192.168.1.50. Use Detectar na rede para achar a tomada sozinho. A senha da tomada, se houver, precisa estar desativada.";
        }
    }

    private static bool CanDetect(string type) => type != "homeassistant" && type != "tapo";

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e) => UpdateType();

    public bool TryBuild(out PlugConfig result, out string error)
    {
        result = _existing ?? PlugConfig.Create("", "shelly", "");
        error = "";

        var name = NameBox.Text.Trim();
        if (name.Length == 0) { error = "Dê um nome para a tomada."; return false; }
        if (_otherNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            error = "Já existe uma tomada com esse nome.";
            return false;
        }

        var type = SelectedType;
        var host = HostBox.Text.Trim();
        if (host.Length == 0)
        {
            error = type == "homeassistant" ? "Informe o endereço do Home Assistant." : "Informe o endereço IP da tomada.";
            return false;
        }

        string? token = null;
        string? entity = null;
        if (type == "homeassistant")
        {
            token = TokenBox.Password.Trim();
            entity = EntityBox.Text.Trim();
            if (token.Length == 0) { error = "Informe o token de acesso do Home Assistant."; return false; }
            if (entity.Length == 0) { error = "Informe a entidade do sensor de potência."; return false; }
        }
        else if (type == "tapo")
        {
            entity = TapoEmailBox.Text.Trim();
            token = TapoPasswordBox.Password;
            if (entity.Length == 0) { error = "Informe o e-mail da conta TP-Link (o mesmo do app Tapo)."; return false; }
            if (token.Length == 0) { error = "Informe a senha da conta TP-Link."; return false; }
            // 13.26: o login da TP-Link só vai para IP privado da rede de casa, na porta padrão.
            var normalizedHost = TapoHost.NormalizeLocal(host);
            if (normalizedHost is null) { error = TapoHost.ValidateLocal(host) ?? "Endereço da tomada inválido."; return false; }
            host = normalizedHost;
        }

        var allowLegacy = type == "tapo" && LegacyCheck.IsChecked == true;
        result = _existing is null
            ? PlugConfig.Create(name, type, host, token, entity, SelectedRole, allowLegacy)
            : _existing with
            {
                Name = name, Type = type, Host = host, Token = token, Entity = entity,
                Role = PlugRoles.Normalize(SelectedRole), AllowLegacyProtocol = allowLegacy
            };
        return true;
    }

    private async void OnDetect(object sender, RoutedEventArgs e)
    {
        DetectButton.IsEnabled = false;
        FoundList.Items.Clear();
        FoundList.Visibility = Visibility.Collapsed;
        ErrorBox.Visibility = Visibility.Collapsed;
        StatusText.Text = "Procurando tomadas na rede (até 20 segundos)...";

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _cts.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var progress = new Progress<string>(message => StatusText.Text = message);
            var found = await PlugDiscovery.ScanAsync(progress, _cts.Token);
            if (found.Count == 0)
            {
                StatusText.Text = "Nenhuma tomada Shelly ou Tasmota encontrada. Confira se ela está no mesmo Wi-Fi do PC, ou digite o endereço IP.";
            }
            else
            {
                foreach (var plug in found)
                    FoundList.Items.Add(new ListBoxItem { Content = plug.Description + "   " + plug.Host, Tag = plug });
                FoundList.Visibility = Visibility.Visible;
                StatusText.Text = $"Encontrada(s): {found.Count}. Clique em uma para usar.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Busca cancelada.";
        }
        finally
        {
            DetectButton.IsEnabled = CanDetect(SelectedType);
        }
    }

    private void OnFoundSelected(object sender, SelectionChangedEventArgs e)
    {
        if (FoundList.SelectedItem is not ListBoxItem { Tag: DiscoveredPlug plug }) return;
        SelectType(plug.Type);
        HostBox.Text = plug.Host;
        UpdateType();
        StatusText.Text = "Selecionada: " + plug.Description + ". Clique em Testar leitura e depois em Salvar.";
    }

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        ErrorBox.Visibility = Visibility.Collapsed;
        if (!TryBuild(out var built, out var error))
        {
            ErrorText.Text = error;
            ErrorBox.Visibility = Visibility.Visible;
            return;
        }

        var source = PlugFactory.Create(built);
        if (source is null)
        {
            StatusText.Text = "Preencha os campos da tomada.";
            return;
        }

        TestButton.IsEnabled = false;
        StatusText.Text = "Lendo a tomada...";
        try
        {
            var reading = await source.ReadAsync();
            var reason = source is IPowerSourceDiagnostics { LastError: { Length: > 0 } tapoError } ? " Motivo: " + tapoError + "." : "";
            StatusText.Text = reading is null
                ? "A tomada não respondeu. Confira o endereço, se ela está ligada e no mesmo Wi-Fi (no Home Assistant, também o token e o nome da entidade)." + reason
                : "Funcionando: " + Fmt.F(reading.Watts, "0.0") + " W medidos agora.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Erro ao ler a tomada: " + ex.Message;
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(out var built, out var error))
        {
            ErrorText.Text = error;
            ErrorBox.Visibility = Visibility.Visible;
            return;
        }
        Result = built;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnClosed(object? sender, EventArgs e) => _cts?.Cancel();
}
