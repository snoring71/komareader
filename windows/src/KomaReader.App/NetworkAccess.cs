using System.Runtime.InteropServices;
using System.Text;
using KomaReader.Core.Remote;

namespace KomaReader.App;

/// <summary>
/// Network libraries' passwords and API keys, kept in Windows Credential Manager (as the iPad
/// keeps them in its Keychain) under "KomaReader/&lt;library id&gt;".
/// </summary>
static class Credentials
{
    const int CRED_TYPE_GENERIC = 1;
    const int CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref CREDENTIAL credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    static string Target(string id) => $"KomaReader/{id}";

    public static void Save(string id, string password)
    {
        var bytes = Encoding.Unicode.GetBytes(password);
        var blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = Target(id),
                Comment = "Comic library password",
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                UserName = "KomaReader",
            };
            if (!CredWrite(ref credential, 0)) Log.Info($"Saving a library password failed ({Marshal.GetLastWin32Error()})");
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    public static string Read(string id)
    {
        if (!CredRead(Target(id), CRED_TYPE_GENERIC, 0, out var pointer)) return "";
        try
        {
            var credential = Marshal.PtrToStructure<CREDENTIAL>(pointer);
            return credential.CredentialBlobSize == 0 ? "" : Marshal.PtrToStringUni(credential.CredentialBlob, credential.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public static void Delete(string id) => CredDelete(Target(id), CRED_TYPE_GENERIC, 0);
}

/// <summary>
/// Signs in to an SMB share, so Windows reads it like any folder (\\server\share). The sign-in
/// lasts until Windows signs out; the app signs in again whenever it opens the library.
/// </summary>
static class NetworkShare
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NETRESOURCE
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string RemoteName;
        public string? Comment;
        public string? Provider;
    }

    const int RESOURCETYPE_DISK = 1;
    const int CONNECT_TEMPORARY = 4;

    [DllImport("mpr.dll", EntryPoint = "WNetAddConnection2W", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection2(ref NETRESOURCE resource, string? password, string? user, int flags);

    /// <summary>Signs in (with the PC's own account when the user name is empty) and checks the folder. Null when it can be read, else why not.</summary>
    public static async Task<string?> ConnectAsync(NetworkSource source, string password)
    {
        var work = Task.Run(() =>
        {
            var resource = new NETRESOURCE { Type = RESOURCETYPE_DISK, RemoteName = source.UncShare };
            var user = string.IsNullOrWhiteSpace(source.User) ? null : source.User.Trim();
            var code = WNetAddConnection2(ref resource, user is null ? null : password, user, CONNECT_TEMPORARY);
            // 1219: already signed in to this server (with these or other details); 85: already connected.
            if (code is 0 or 1219 or 85)
            {
                return Directory.Exists(source.UncPath)
                    ? null
                    : code == 1219
                        ? $"This PC is already signed in to {source.Host} with another user name. Sign out of it in File Explorer (or restart), then try again."
                        : $"The folder “{source.Folder}” wasn't found in {source.Share} on {source.Host}.";
            }
            return Explain(code, source);
        });
        // Windows can take a minute to give up on a computer that doesn't answer.
        var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(15)));
        return finished == work ? await work : Unreachable(source);
    }

    static string Unreachable(NetworkSource source) =>
        $"Couldn't reach {source.Host}. Check that it's the computer's address (not the router's), that it's on the same network, "
        + "and that file sharing is allowed through its firewall (on Windows, set the network to Private).";

    static string Explain(int code, NetworkSource source) => code switch
    {
        53 or 1231 or 1203 or 64 or 121 => Unreachable(source),
        67 => $"{source.Host} has no shared folder called “{source.Share}”. Check the share name.",
        5 or 86 or 1326 or 1327 or 1330 or 1331 or 2202 =>
            $"{source.Host} refused the user name or password. A Windows PC needs its account's user name and password; "
            + "with a Microsoft account, use its email and password (not your PIN). Leave the user name empty to sign in as this PC's own account.",
        _ => $"Couldn't connect to {source.Share} on {source.Host} (Windows error {code}: {new System.ComponentModel.Win32Exception(code).Message}).",
    };
}
