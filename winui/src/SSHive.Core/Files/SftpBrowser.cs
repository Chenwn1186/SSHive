using Renci.SshNet;
using Renci.SshNet.Sftp;
using SSHive.Core.Logging;
using SSHive.Core.Ssh;

namespace SSHive.Core.Files;

/// <summary>远端目录项。</summary>
public sealed record RemoteEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long Length,
    DateTimeOffset Modified,
    string Permissions);

/// <summary>SFTP 浏览与文件操作（对应 Flutter 版文件管理器的数据层）。</summary>
public sealed class SftpBrowser
{
    private readonly SshSession _session;

    public SftpBrowser(SshSession session) => _session = session;

    public static string Join(string directory, string name)
    {
        if (string.IsNullOrEmpty(directory) || directory == "/")
        {
            return "/" + name;
        }

        return directory.TrimEnd('/') + "/" + name;
    }

    public static string ParentOf(string path)
    {
        if (string.IsNullOrEmpty(path) || path == "/")
        {
            return "/";
        }

        var trimmed = path.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        return index <= 0 ? "/" : trimmed[..index];
    }

    public static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        return index < 0 ? trimmed : trimmed[(index + 1)..];
    }

    /// <summary>列出目录（"." ".." 会被过滤掉，目录在前、同类按名称排序）。</summary>
    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        var files = await Task.Run(() => sftp.ListDirectory(path).ToList(), ct).ConfigureAwait(false);

        var entries = files
            .Where(f => f.Name is not ("." or ".."))
            .Select(f => new RemoteEntry(
                f.Name,
                Join(path, f.Name),
                f.IsDirectory,
                f.Length,
                f.LastWriteTimeUtc,
                FormatPermissions(f)))
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LogBus.Instance.Debug("Files", $"{path}: {entries.Count} 项");
        return entries;
    }

    public async Task<RemoteEntry> GetAttributesAsync(string path, CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        var attributes = await Task.Run(() => sftp.GetAttributes(path), ct).ConfigureAwait(false);
        return new RemoteEntry(
            NameOf(path),
            path,
            attributes.IsDirectory,
            attributes.Size,
            attributes.LastWriteTimeUtc,
            FormatPermissions(attributes));
    }

    /// <summary>下载到本地（带进度、可取消）。</summary>
    public async Task DownloadAsync(
        string remotePath,
        string localPath,
        IProgress<(long Received, long? Total)>? progress = null,
        CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var stream = File.Create(localPath);
        long? total = null;
        try
        {
            total = sftp.GetAttributes(remotePath).Size;
        }
        catch (Exception ex)
        {
            LogBus.Instance.Debug("Files", $"读取文件大小失败：{ex.Message}");
        }

        var reporter = progress is null
            ? null
            : new Progress<DownloadFileProgressReport>(report =>
                progress.Report(((long)report.TotalBytesDownloaded, total)));

        await sftp.DownloadFileAsync(remotePath, stream, reporter!, ct).ConfigureAwait(false);
        LogBus.Instance.Info("Files", $"已下载 {remotePath} → {localPath}");
    }

    /// <summary>递归下载整个目录（保持相对目录结构），进度按文件数汇报。</summary>
    public async Task DownloadDirectoryAsync(
        string remoteDirectory,
        string localDirectory,
        IProgress<(int Done, int Total, string Current)>? progress = null,
        CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        var files = await Task.Run(() => CollectFiles(sftp, remoteDirectory), ct).ConfigureAwait(false);
        Directory.CreateDirectory(localDirectory);

        var done = 0;
        foreach (var (remotePath, relative) in files)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(localDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            var targetDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            await using (var stream = File.Create(target))
            {
                await sftp.DownloadFileAsync(remotePath, stream, ct).ConfigureAwait(false);
            }

            done++;
            progress?.Report((done, files.Count, relative));
        }

        LogBus.Instance.Info("Files", $"已下载目录 {remoteDirectory} → {localDirectory}（{done} 个文件）");
    }

    private static List<(string RemotePath, string Relative)> CollectFiles(SftpClient sftp, string root)
    {
        var result = new List<(string, string)>();
        var pending = new Stack<(string Path, string Relative)>();
        pending.Push((root, string.Empty));

        while (pending.Count > 0)
        {
            var (path, relative) = pending.Pop();
            foreach (var entry in sftp.ListDirectory(path))
            {
                if (entry.Name is "." or "..")
                {
                    continue;
                }

                var childRelative = string.IsNullOrEmpty(relative) ? entry.Name : relative + "/" + entry.Name;
                var childPath = Join(path, entry.Name);
                if (entry.IsDirectory)
                {
                    pending.Push((childPath, childRelative));
                }
                else
                {
                    result.Add((childPath, childRelative));
                }
            }
        }

        return result;
    }

    /// <summary>确保远端目录存在（逐级创建缺失的目录）。</summary>
    public async Task EnsureDirectoryAsync(string path, CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        var current = string.Empty;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + part;
            var directory = current;
            var exists = await Task.Run(() => sftp.Exists(directory), ct).ConfigureAwait(false);
            if (!exists)
            {
                await Task.Run(() => sftp.CreateDirectory(directory), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>上传本地文件到远端（带进度、可取消）。</summary>
    public async Task UploadAsync(
        string localPath,
        string remotePath,
        IProgress<(long Sent, long Total)>? progress = null,
        bool canOverride = true,
        CancellationToken ct = default,
        UploadPauseController? pause = null)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        var total = new FileInfo(localPath).Length;
        var reporter = progress is null
            ? null
            : new Progress<UploadFileProgressReport>(report =>
                progress.Report(((long)report.TotalBytesUploaded, total)));

        await using var stream = new PausableFileStream(File.OpenRead(localPath), pause, ct);
        await sftp.UploadFileAsync(stream, remotePath, canOverride, reporter!, ct).ConfigureAwait(false);
        LogBus.Instance.Info("Files", $"已上传 {localPath} → {remotePath}");
    }

    /// <summary>读取文本预览（最多 <paramref name="maxBytes"/> 字节，超出部分截断）。</summary>
    public async Task<(byte[] Bytes, bool Truncated)> ReadAsync(
        string remotePath,
        int maxBytes,
        CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);

        return await Task.Run(() =>
        {
            using var stream = sftp.OpenRead(remotePath);
            var buffer = new byte[maxBytes];
            var total = 0;
            while (total < maxBytes)
            {
                var read = stream.Read(buffer, total, maxBytes - total);
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            var truncated = total == maxBytes;
            if (truncated)
            {
                truncated = stream.ReadByte() >= 0;
            }

            return (buffer.AsSpan(0, total).ToArray(), truncated);
        }, ct).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        await Task.Run(() => sftp.CreateDirectory(path), ct).ConfigureAwait(false);
        LogBus.Instance.Info("Files", $"新建目录 {path}");
    }

    public async Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        await Task.Run(() => sftp.RenameFile(oldPath, newPath), ct).ConfigureAwait(false);
        LogBus.Instance.Info("Files", $"重命名 {oldPath} → {newPath}");
    }

    public async Task DeleteAsync(string path, bool isDirectory, CancellationToken ct = default)
    {
        var sftp = await _session.GetSftpAsync(ct).ConfigureAwait(false);
        await Task.Run(() =>
        {
            if (isDirectory)
            {
                sftp.DeleteDirectory(path);
            }
            else
            {
                sftp.DeleteFile(path);
            }
        }, ct).ConfigureAwait(false);
        LogBus.Instance.Info("Files", $"已删除 {path}");
    }

    private static string FormatPermissions(ISftpFile file) => FormatPermissions(file.Attributes);

    private static string FormatPermissions(SftpFileAttributes? attributes)
    {
        if (attributes is null)
        {
            return "-";
        }

        return string.Create(9, attributes, static (span, a) =>
        {
            span[0] = a.OwnerCanRead ? 'r' : '-';
            span[1] = a.OwnerCanWrite ? 'w' : '-';
            span[2] = a.OwnerCanExecute ? 'x' : '-';
            span[3] = a.GroupCanRead ? 'r' : '-';
            span[4] = a.GroupCanWrite ? 'w' : '-';
            span[5] = a.GroupCanExecute ? 'x' : '-';
            span[6] = a.OthersCanRead ? 'r' : '-';
            span[7] = a.OthersCanWrite ? 'w' : '-';
            span[8] = a.OthersCanExecute ? 'x' : '-';
        });
    }
}
