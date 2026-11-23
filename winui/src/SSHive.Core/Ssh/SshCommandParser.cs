using System.Globalization;
using System.Text;

namespace SSHive.Core.Ssh;

/// <summary>一条由 <c>-L</c> 解析出的本地端口转发。</summary>
public sealed record ParsedTunnel(int LocalPort, string RemoteHost, int RemotePort);

/// <summary><c>ssh</c> 命令解析结果。</summary>
public sealed class ParsedSshCommand
{
    public string? Username { get; init; }

    public string? Host { get; init; }

    public int Port { get; init; } = 22;

    public IReadOnlyList<ParsedTunnel> Tunnels { get; init; } = Array.Empty<ParsedTunnel>();

    public int? SocksPort { get; init; }

    /// <summary>非致命提示（如忽略了 <c>-i</c> / <c>-R</c> 等）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>解析失败；<see cref="Exception.Message"/> 可直接展示给用户。</summary>
public sealed class SshCommandFormatException : Exception
{
    public SshCommandFormatException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// 解析 OpenSSH 风格的 ssh 命令行，自动提取服务器与端口转发配置。
/// <para>逐行移植自 <c>lib/services/ssh_command_parser.dart</c>（16 个用例是行为契约）。</para>
/// <para>支持：</para>
/// <list type="bullet">
/// <item><c>-L [bind:]localPort:remoteHost:remotePort</c>（可多个；短格式 <c>localPort:remotePort</c>）</item>
/// <item><c>-D port</c>（SOCKS5 动态转发）</item>
/// <item><c>-p port</c> / <c>-o Port=port</c></item>
/// <item><c>user@host</c>（无用户名也可）</item>
/// <item>引号包裹的参数、IPv6 方括号；<c>-N -f -C -v -i ...</c> 等无关参数忽略/提示</item>
/// </list>
/// </summary>
public static class SshCommandParser
{
    /// <summary>需要携带值（下一 token 是值）的参数。</summary>
    private static readonly HashSet<string> ValueFlags = new(StringComparer.Ordinal)
    {
        "p", "L", "D", "o", "i", "l", "J", "W", "b", "e", "F", "G", "c", "m", "s", "w",
    };

    public static ParsedSshCommand Parse(string input)
    {
        var tokens = Tokenize(input);
        var warnings = new List<string>();

        // 去掉开头的 ssh / ssh.exe / 带路径的 ssh
        while (tokens.Count > 0)
        {
            var fileName = tokens[0].Split('/', '\\')[^1];
            if (fileName.Equals("ssh", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("ssh.exe", StringComparison.OrdinalIgnoreCase))
            {
                tokens.RemoveAt(0);
            }
            else
            {
                break;
            }
        }

        if (tokens.Count == 0)
        {
            throw new SshCommandFormatException("命令为空");
        }

        string? username = null;
        string? host;
        string? destination = null;
        var port = 22;
        int? socksPort = null;
        var tunnels = new List<ParsedTunnel>();

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Length > 1 && token[0] == '-')
            {
                var flag = token[1..];
                if (flag.Length > 1 && flag[0] == 'L')
                {
                    // -L8080:host:80 紧贴形式
                    tunnels.Add(ParseLocalForward(flag[1..]));
                }
                else if (flag.Length > 1 && flag[0] == 'D')
                {
                    socksPort = ParsePort(flag[1..], "-D 端口");
                }
                else if (flag.Length > 1 && flag[0] == 'p')
                {
                    port = ParsePort(flag[1..], "-p 端口");
                }
                else if (ValueFlags.Contains(flag))
                {
                    if (i + 1 >= tokens.Count)
                    {
                        throw new SshCommandFormatException($"参数 -{flag} 缺少值");
                    }

                    var value = tokens[i + 1];
                    switch (flag)
                    {
                        case "p":
                            port = ParsePort(value, "-p 端口");
                            break;
                        case "L":
                            tunnels.Add(ParseLocalForward(value));
                            break;
                        case "D":
                            socksPort = ParsePort(value, "-D 端口");
                            break;
                        case "o":
                            var eq = value.IndexOf('=', StringComparison.Ordinal);
                            if (eq > 0)
                            {
                                var key = value[..eq].Trim();
                                var optionValue = value[(eq + 1)..].Trim();
                                if (key.Equals("port", StringComparison.OrdinalIgnoreCase))
                                {
                                    port = ParsePort(optionValue, "-o Port");
                                }
                                else
                                {
                                    warnings.Add($"已忽略选项 -o {key}={optionValue}");
                                }
                            }

                            break;
                        case "i":
                            warnings.Add($"已忽略私钥参数 -i {value}（请在编辑页手动粘贴私钥）");
                            break;
                        default:
                            warnings.Add($"已忽略参数 -{flag} {value}");
                            break;
                    }

                    i++; // 跳过值 token
                }

                // 其余为布尔开关（-N -f -C -v -4 -6 -A 等），忽略
            }
            else
            {
                // 第一个非选项 token 即目标地址
                destination ??= token;
            }
        }

        if (string.IsNullOrEmpty(destination))
        {
            throw new SshCommandFormatException("未找到 user@host 目标地址");
        }

        var rest = destination;
        var at = rest.LastIndexOf('@');
        if (at >= 0)
        {
            username = rest[..at];
            rest = rest[(at + 1)..];
            if (username.Length == 0)
            {
                throw new SshCommandFormatException($"目标地址无效: \"{destination}\"");
            }
        }

        host = StripBrackets(rest);
        // 兼容 host:port 形式（未用 -p 时）
        var colon = host.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && !host.Contains('[', StringComparison.Ordinal))
        {
            var hostPort = ParsePort(host[(colon + 1)..], "目标端口");
            if (port == 22)
            {
                port = hostPort;
            }

            host = host[..colon];
        }

        if (host.Length == 0)
        {
            throw new SshCommandFormatException($"目标地址无效: \"{destination}\"");
        }

        return new ParsedSshCommand
        {
            Username = username,
            Host = host,
            Port = port,
            Tunnels = tunnels,
            SocksPort = socksPort,
            Warnings = warnings,
        };
    }

    /// <summary>按空白分词，支持单/双引号包裹。</summary>
    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var buffer = new StringBuilder();
        var inSingle = false;
        var inDouble = false;

        foreach (var ch in input)
        {
            if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if ((ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r') && !inSingle && !inDouble)
            {
                if (buffer.Length > 0)
                {
                    tokens.Add(buffer.ToString());
                    buffer.Clear();
                }
            }
            else
            {
                buffer.Append(ch);
            }
        }

        if (buffer.Length > 0)
        {
            tokens.Add(buffer.ToString());
        }

        return tokens;
    }

    /// <summary>冒号切分（方括号内的冒号忽略，用于 IPv6）。</summary>
    private static List<string> SplitColon(string value)
    {
        var parts = new List<string>();
        var buffer = new StringBuilder();
        var inBracket = false;

        foreach (var ch in value)
        {
            switch (ch)
            {
                case '[':
                    inBracket = true;
                    buffer.Append(ch);
                    break;
                case ']':
                    inBracket = false;
                    buffer.Append(ch);
                    break;
                case ':' when !inBracket:
                    parts.Add(buffer.ToString());
                    buffer.Clear();
                    break;
                default:
                    buffer.Append(ch);
                    break;
            }
        }

        parts.Add(buffer.ToString());
        return parts;
    }

    private static string StripBrackets(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            return trimmed[1..^1];
        }

        return trimmed;
    }

    private static int ParsePort(string raw, string what)
    {
        if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value <= 0 ||
            value > 65535)
        {
            throw new SshCommandFormatException($"{what} 无效: \"{raw}\"");
        }

        return value;
    }

    /// <summary>解析一条 <c>-L</c> 规格。</summary>
    private static ParsedTunnel ParseLocalForward(string spec)
    {
        var parts = SplitColon(spec).Select(static p => p.Trim()).ToArray();

        // 可能的形态：
        //   localPort:remotePort
        //   localPort:remoteHost:remotePort
        //   bind:localPort:remoteHost:remotePort
        // 先判断第一个是不是端口号（决定是否有 bind 地址）
        var index = 0;
        if (!int.TryParse(StripBrackets(parts[0]), NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
            parts.Length > 2)
        {
            index = 1;
        }

        if (parts.Length - index < 2)
        {
            throw new SshCommandFormatException($"-L 参数无效: \"{spec}\"（应为 本地端口:远程主机:远程端口）");
        }

        var localPort = ParsePort(parts[index], "-L 本地端口");
        var remotePort = ParsePort(parts[^1], "-L 远程端口");
        var remoteHost = parts.Length - index == 2 ? "localhost" : StripBrackets(parts[index + 1]);
        if (remoteHost.Length == 0)
        {
            throw new SshCommandFormatException($"-L 参数无效: \"{spec}\"（远程主机为空）");
        }

        // bind 地址（如 0.0.0.0 / [::1]）仅用于识别格式；本应用只监听 127.0.0.1。
        return new ParsedTunnel(localPort, remoteHost, remotePort);
    }
}
