using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SSHive.Core.Logging;
using SSHive.Core.Models;

namespace SSHive.Core.Storage;

/// <summary>一个服务器的敏感信息（与 <c>ServerConfig</c> 按 id 关联）。</summary>
public sealed class ServerSecret
{
    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("privateKey")]
    public string? PrivateKey { get; set; }

    [JsonPropertyName("passphrase")]
    public string? Passphrase { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        string.IsNullOrEmpty(Password) && string.IsNullOrEmpty(PrivateKey) && string.IsNullOrEmpty(Passphrase);
}

/// <summary>
/// 凭据存储：DPAPI（CurrentUser）加密的 JSON 文件 <c>%LOCALAPPDATA%\SSHive\secrets.dat</c>。
/// <para>
/// 选用 DPAPI 的原因：无需管理员权限、无需额外密钥管理，密文与当前 Windows 用户绑定；
/// 与旧版（Flutter 用 AES-GCM + 凭据管理器密钥）安全等级相当。
/// </para>
/// </summary>
public sealed class SecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SSHive.Secrets.v1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _mapGate = new();
    private Dictionary<string, ServerSecret> _secrets = new(StringComparer.Ordinal);

    public SecretStore(string? path = null) => _path = path ?? AppPaths.SecretsFile;

    public string Path => _path;

    /// <summary>读取并解密。文件不存在/空文件视为"没有凭据"；损坏的密文会被改名保留。</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var encrypted = await File.ReadAllBytesAsync(_path, ct).ConfigureAwait(false);
            if (encrypted.Length == 0)
            {
                return;
            }

            var plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            var map = JsonSerializer.Deserialize<Dictionary<string, ServerSecret>>(plain, JsonOptions);
            if (map is not null)
            {
                lock (_mapGate)
                {
                    _secrets = new Dictionary<string, ServerSecret>(map, StringComparer.Ordinal);
                }
            }
        }
        catch (CryptographicException ex)
        {
            LogBus.Instance.Error("Store", $"凭据解密失败（可能换了 Windows 用户）：{ex.Message}");
            Quarantine();
        }
        catch (JsonException ex)
        {
            LogBus.Instance.Error("Store", $"凭据文件格式错误：{ex.Message}");
            Quarantine();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogBus.Instance.Error("Store", $"读取凭据失败：{ex.Message}");
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Dictionary<string, ServerSecret> snapshot;
            lock (_mapGate)
            {
                snapshot = new Dictionary<string, ServerSecret>(_secrets, StringComparer.Ordinal);
            }

            var plain = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
            var encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            await FileUtil.WriteAtomicAsync(_path, encrypted, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public ServerSecret? Get(string serverId)
    {
        lock (_mapGate)
        {
            return _secrets.TryGetValue(serverId, out var secret) ? secret : null;
        }
    }

    public void Set(string serverId, ServerSecret secret)
    {
        lock (_mapGate)
        {
            _secrets[serverId] = secret;
        }
    }

    public void Remove(string serverId)
    {
        lock (_mapGate)
        {
            _secrets.Remove(serverId);
        }
    }

    public IReadOnlyDictionary<string, ServerSecret> Snapshot()
    {
        lock (_mapGate)
        {
            return new Dictionary<string, ServerSecret>(_secrets, StringComparer.Ordinal);
        }
    }

    /// <summary>把凭据回填到服务器对象（供 <c>SshSession</c> 使用）。</summary>
    public void Hydrate(ServerConfig server)
    {
        var secret = Get(server.Id);
        if (secret is null)
        {
            return;
        }

        server.Password = secret.Password;
        server.PrivateKey = secret.PrivateKey;
        server.Passphrase = secret.Passphrase;
    }

    private void Quarantine()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var bad = $"{_path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(_path, bad, overwrite: true);
            LogBus.Instance.Warn("Store", $"无法解密的凭据文件已另存：{bad}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogBus.Instance.Warn("Store", $"凭据文件另存失败：{ex.Message}");
        }
    }
}
