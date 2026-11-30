using System.IO;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// WorkBuddy 静默签到凭据的本机加密存储：
/// 使用 Windows 当前用户 DPAPI（CryptProtectData）加密后通过 AtomicFile 原子写入，
/// 磁盘及临时文件中不出现明文令牌；退出/断开时配合 LoginFile 防止文件占用导致幽灵恢复。
/// </summary>
internal sealed class DpapiWorkBuddyCredentialStore : IWorkBuddyCredentialStore
{
    private readonly string _path;
    private readonly LoginFile _login;
    private readonly object _gate = new();
    private readonly HashSet<string> _knownIds = new(StringComparer.Ordinal);

    public DpapiWorkBuddyCredentialStore(string path)
    {
        _path = path;
        _login = new LoginFile(path);
    }

    public WorkBuddyCredentialLoadResult Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
                return new(WorkBuddyCredentialLoadStatus.None, null);

            var json = Dpapi.Load(_path);
            if (json == null)
                return new(WorkBuddyCredentialLoadStatus.Corrupt, null, "无法通过当前用户 DPAPI 解密凭据文件");

            var cred = WorkBuddySilentCredential.Parse(json);
            if (cred == null)
                return new(WorkBuddyCredentialLoadStatus.Corrupt, null, "本地加密凭据格式无效");

            var check = _login.Check(cred.CredentialId);
            if (check == CredentialCheck.Revoked)
            {
                _login.Cleanup();
                return new(WorkBuddyCredentialLoadStatus.None, null);
            }
            if (check == CredentialCheck.Unknown)
                return new(WorkBuddyCredentialLoadStatus.Unknown, null, "退出标记暂时不可读");

            if (!string.IsNullOrEmpty(cred.CredentialId))
                _knownIds.Add(cred.CredentialId);

            return new(WorkBuddyCredentialLoadStatus.Ok, cred);
        }
    }

    public bool TrySave(WorkBuddySilentCredential credential, out string? error)
    {
        lock (_gate)
        {
            error = null;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                if (!Dpapi.TrySave(_path, credential.Serialize(), out error))
                    return false;
                if (!string.IsNullOrEmpty(credential.CredentialId))
                    _knownIds.Add(credential.CredentialId);
                _login.Saved();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    public LogoutOutcome Clear(IEnumerable<string> knownCredentialIds)
    {
        lock (_gate)
        {
            foreach (var id in knownCredentialIds)
            {
                if (!string.IsNullOrEmpty(id))
                    _knownIds.Add(id);
            }
            var res = _login.Logout(_knownIds);
            if (res == LogoutOutcome.Removed)
                _knownIds.Clear();
            return res;
        }
    }
}
