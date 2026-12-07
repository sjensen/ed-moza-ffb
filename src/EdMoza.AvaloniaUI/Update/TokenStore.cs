using System;
using System.Runtime.InteropServices;

namespace EdMoza.AvaloniaUI.Update
{
    /// <summary>
    /// Abstraction over wherever the GitHub fine-grained PAT lives. The production
    /// implementation is the Windows Credential Manager (so the token is NEVER written
    /// to config.json — config is copied/carried between builds and could leak the
    /// secret); tests inject a simple in-memory store.
    /// </summary>
    public interface IGitHubTokenStore
    {
        bool HasToken();
        string? GetToken();
        void SetToken(string token);
        void Clear();
    }

    /// <summary>
    /// Windows Credential Manager backed token store (target
    /// <c>EDMozaBridge/GitHubToken</c>) via CredRead/CredWrite, so the operator's
    /// fine-grained PAT (repos scope: contents:read) survives app restarts but never
    /// touches a file that rides along with a build. Safe to load on non-Windows
    /// (tests under WSL, the headless runner): every call degrades to "no token"
    /// rather than throwing, so the GUI and CI share one code path.
    /// </summary>
    public sealed class CredentialManagerTokenStore : IGitHubTokenStore, IDisposable
    {
        // Windows Credential Manager constants / structures (CredRead, CredWrite, CredFree).
        private const int CredTypeGeneric = 1;
        private const int CredPersistLocalMachine = 2;
        // No generic flags for CredRead.
        private const int CredReadFlags = 0;

        public const string TargetName = "EDMozaBridge/GitHubToken";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public int Flags;
            public int Type;
            public IntPtr TargetNamePtr;
            public IntPtr CommentPtr;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAliasPtr;
            public IntPtr UserNamePtr;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NativeCredential
        {
            public int Flags;
            public int Type;
            public string? TargetName;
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

        [DllImport("Advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

        [DllImport("Advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CredWrite(ref NativeCredential userCredential, int flags);

        [DllImport("Advapi32.dll", SetLastError = true)]
        private static extern void CredFree(IntPtr cred);

        public bool HasToken() => !string.IsNullOrEmpty(GetToken());

        public string? GetToken()
        {
            // The token lives in the Windows Credential Manager; there is no store to
            // read on other OSes (tests run under WSL must degrade gracefully).
            if (!OperatingSystem.IsWindows()) return null;
            if (!CredRead(TargetName, CredTypeGeneric, CredReadFlags, out IntPtr cred))
                return null;                                  // not stored (entry simply absent)
            try
            {
                if (cred == IntPtr.Zero) return null;
                var native = Marshal.PtrToStructure<Credential>(cred);
                if (native.CredentialBlob == IntPtr.Zero || native.CredentialBlobSize <= 0)
                    return null;
                byte[] blob = new byte[native.CredentialBlobSize];
                Marshal.Copy(native.CredentialBlob, blob, 0, blob.Length);
                return System.Text.Encoding.Unicode.GetString(blob);
            }
            finally
            {
                CredFree(cred);
            }
        }

        public void SetToken(string token)
        {
            if (!OperatingSystem.IsWindows()) return;        // no-op on non-Windows
            if (string.IsNullOrEmpty(token)) { Clear(); return; }
            byte[] bytes = System.Text.Encoding.Unicode.GetBytes(token);
            var native = new NativeCredential
            {
                TargetName = TargetName,
                Type = CredTypeGeneric,
                Persist = CredPersistLocalMachine,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = Marshal.AllocHGlobal(bytes.Length),
                UserName = Environment.UserName
            };
            try
            {
                Marshal.Copy(bytes, 0, native.CredentialBlob, bytes.Length);
                CredWrite(ref native, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(native.CredentialBlob);
            }
        }

        public void Clear()
        {
            if (!OperatingSystem.IsWindows()) return;
            if (CredRead(TargetName, CredTypeGeneric, CredReadFlags, out IntPtr cred))
            {
                try { CredFree(cred); } catch { /* ignore */ }
            }
            // Delete by writing an empty generic credential.
            var native = new NativeCredential { TargetName = TargetName, Type = CredTypeGeneric, Persist = CredPersistLocalMachine };
            CredWrite(ref native, 0);
        }

        public void Dispose() { }
    }
}