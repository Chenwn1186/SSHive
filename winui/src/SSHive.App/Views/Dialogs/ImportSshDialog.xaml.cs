using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.Core.Ssh;

namespace SSHive.App.Views.Dialogs;

/// <summary>粘贴 ssh 命令，解析出服务器与端口转发后导入。</summary>
public sealed partial class ImportSshDialog : ContentDialog
{
    private ParsedSshCommand? _parsed;

    public ImportSshDialog()
    {
        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
        Opened += (_, _) => CommandBox.Focus(FocusState.Programmatic);
    }

    public ParsedSshCommand? Result { get; private set; }

    private void OnParseClick(object sender, RoutedEventArgs e)
    {
        _parsed = null;
        PreviewText.Text = string.Empty;

        if (string.IsNullOrWhiteSpace(CommandBox.Text))
        {
            PreviewText.Text = "请先粘贴 ssh 命令";
            return;
        }

        try
        {
            var parsed = SshCommandParser.Parse(CommandBox.Text);
            _parsed = parsed;

            var builder = new StringBuilder();
            builder.AppendLine($"服务器：{parsed.Username ?? "(无用户名)"}@{parsed.Host}:{parsed.Port}");
            if (parsed.SocksPort is { } socks)
            {
                builder.AppendLine($"SOCKS5：127.0.0.1:{socks}");
            }

            if (parsed.Tunnels.Count == 0)
            {
                builder.AppendLine("没有 -L 端口转发");
            }
            else
            {
                builder.AppendLine($"端口转发 {parsed.Tunnels.Count} 条：");
                foreach (var tunnel in parsed.Tunnels)
                {
                    builder.AppendLine(
                        $"  · 127.0.0.1:{tunnel.LocalPort} → {tunnel.RemoteHost}:{tunnel.RemotePort}");
                }
            }

            foreach (var warning in parsed.Warnings)
            {
                builder.AppendLine($"提示：{warning}");
            }

            builder.AppendLine();
            builder.Append("导入后请在编辑页补上密码或私钥。");
            PreviewText.Text = builder.ToString();
        }
        catch (SshCommandFormatException ex)
        {
            PreviewText.Text = $"解析失败：{ex.Message}";
        }
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_parsed is null)
        {
            OnParseClick(sender, new RoutedEventArgs());
            if (_parsed is null)
            {
                args.Cancel = true;
                return;
            }
        }

        Result = _parsed;
    }
}
