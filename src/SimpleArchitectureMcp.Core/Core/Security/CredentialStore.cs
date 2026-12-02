using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SimpleArchitectureMcp.Server.Core.Security;

/// <summary>
/// Where the single-system Skill CLIs keep tokens: the operating system's credential store (Windows Credential
/// Manager, macOS Keychain, the Secret Service on Linux desktops), so that no token sits in a file an agent can read.
/// Where there is none (headless Linux, WSL, containers), a file readable only by the user is the fallback.
/// <c>SIMPLE_ARCHITECTURE_CREDENTIALS=file</c> forces the file.
/// </summary>
public abstract class CredentialStore
{
    /// <summary>Shown by <c>config</c> and <c>status</c>, e.g. "Windows Credential Manager".</summary>
    public abstract string Name { get; }

    public abstract string? Read(string service, string account);

    public abstract void Write(string service, string account, string secret);

    public abstract void Delete(string service, string account);

    private static CredentialStore? _current;
    private static readonly AsyncLocal<CredentialStore?> Scoped = new();

    /// <summary>The store for this machine; probed once.</summary>
    public static CredentialStore Current => Scoped.Value ?? (_current ??= Create());

    /// <summary>Tests: use another store in the current async flow (call it in the test itself).</summary>
    internal static void Use(CredentialStore? store) => Scoped.Value = store;

    private static CredentialStore Create()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("SIMPLE_ARCHITECTURE_CREDENTIALS"), "file", StringComparison.OrdinalIgnoreCase))
        {
            return new FileCredentialStore(FileCredentialStore.DefaultPath());
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsCredentialStore();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacKeychainStore();
        }

        return SecretServiceStore.TryCreate() is { } secretService
            ? new FallbackStore(secretService, new FileCredentialStore(FileCredentialStore.DefaultPath()))
            : new FileCredentialStore(FileCredentialStore.DefaultPath());
    }
}

/// <summary>A file readable only by the user (0600 on Linux and macOS): <c>~/.config/simple-architecture-mcp/credentials.json</c>.</summary>
public sealed class FileCredentialStore(string path) : CredentialStore
{
    private static readonly Lock Gate = new();

    public override string Name => $"file {path}";

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "simple-architecture-mcp", "credentials.json");

    public override string? Read(string service, string account) =>
        Load()[Key(service, account)] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public override void Write(string service, string account, string secret) => Update(root => root[Key(service, account)] = secret);

    public override void Delete(string service, string account) => Update(root => root.Remove(Key(service, account)));

    private static string Key(string service, string account) => $"{service}|{account}";

    private JsonObject Load()
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o ? o : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Update(Action<JsonObject> change)
    {
        lock (Gate)
        {
            var root = Load();
            change(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.Delete(temp);
            using (var stream = new FileStream(temp, Settings.SettingsStore.PrivateFile()))
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                root.WriteTo(writer);
            }

            File.Move(temp, path, overwrite: true);
        }
    }
}

/// <summary>The Secret Service first; the file when the keyring is locked or not running (e.g. an SSH session).</summary>
internal sealed class FallbackStore(CredentialStore primary, CredentialStore fallback) : CredentialStore
{
    private bool _usingFallback;

    public override string Name => _usingFallback ? fallback.Name : primary.Name;

    public override string? Read(string service, string account)
    {
        try
        {
            return primary.Read(service, account) ?? fallback.Read(service, account);
        }
        catch (CredentialStoreException)
        {
            _usingFallback = true;
            return fallback.Read(service, account);
        }
    }

    public override void Write(string service, string account, string secret)
    {
        try
        {
            primary.Write(service, account, secret);
            fallback.Delete(service, account);
        }
        catch (CredentialStoreException)
        {
            _usingFallback = true;
            fallback.Write(service, account, secret);
        }
    }

    public override void Delete(string service, string account)
    {
        try
        {
            primary.Delete(service, account);
        }
        catch (CredentialStoreException)
        {
        }

        fallback.Delete(service, account);
    }
}

public sealed class CredentialStoreException(string message) : IOException(message);

/// <summary>Windows Credential Manager, generic credentials, persisted on this machine only (they don't roam).</summary>
internal sealed partial class WindowsCredentialStore : CredentialStore
{
    private const uint Generic = 1, LocalMachine = 2, NotFound = 1168;

    public override string Name => "Windows Credential Manager";

    private static string Target(string service, string account) => $"{service}:{account}";

    public override unsafe string? Read(string service, string account)
    {
        if (!CredReadW(Target(service, account), Generic, 0, out var pointer))
        {
            var error = (uint)Marshal.GetLastPInvokeError();
            return error == NotFound ? null : throw new CredentialStoreException($"Credential Manager: error {error}");
        }

        try
        {
            var credential = (Credential*)pointer;
            return Encoding.UTF8.GetString((byte*)credential->CredentialBlob, (int)credential->CredentialBlobSize);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public override unsafe void Write(string service, string account, string secret)
    {
        var target = Marshal.StringToHGlobalUni(Target(service, account));
        var user = Marshal.StringToHGlobalUni(account);
        var blob = Encoding.UTF8.GetBytes(secret);
        try
        {
            fixed (byte* data = blob)
            {
                var credential = new Credential
                {
                    Type = Generic,
                    TargetName = target,
                    UserName = user,
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = (IntPtr)data,
                    Persist = LocalMachine,
                };
                if (!CredWriteW(ref credential, 0))
                {
                    throw new CredentialStoreException($"Credential Manager: error {Marshal.GetLastPInvokeError()}");
                }
            }
        }
        finally
        {
            Array.Clear(blob);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(user);
        }
    }

    public override void Delete(string service, string account)
    {
        if (!CredDeleteW(Target(service, account), Generic, 0) && (uint)Marshal.GetLastPInvokeError() != NotFound)
        {
            throw new CredentialStoreException($"Credential Manager: error {Marshal.GetLastPInvokeError()}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public uint LastWrittenLow;
        public uint LastWrittenHigh;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWriteW(ref Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    private static partial void CredFree(IntPtr buffer);
}

/// <summary>
/// The macOS login keychain. The item's access list names the program that created it, so other programs (an agent's
/// shell, for instance) get a prompt before they can read the token.
/// </summary>
internal sealed partial class MacKeychainStore : CredentialStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ItemNotFound = -25300;

    public override string Name => "macOS Keychain";

    public override string? Read(string service, string account)
    {
        var (s, a) = (Encoding.UTF8.GetBytes(service), Encoding.UTF8.GetBytes(account));
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)s.Length, s, (uint)a.Length, a, out var length, out var data, out var item);
        if (status == ItemNotFound)
        {
            return null;
        }

        Check(status);
        try
        {
            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, (int)length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            SecKeychainItemFreeContent(IntPtr.Zero, data);
            CFRelease(item);
        }
    }

    public override void Write(string service, string account, string secret)
    {
        var (s, a, p) = (Encoding.UTF8.GetBytes(service), Encoding.UTF8.GetBytes(account), Encoding.UTF8.GetBytes(secret));
        try
        {
            var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)s.Length, s, (uint)a.Length, a, out _, out var data, out var item);
            if (status == ItemNotFound)
            {
                Check(SecKeychainAddGenericPassword(IntPtr.Zero, (uint)s.Length, s, (uint)a.Length, a, (uint)p.Length, p, IntPtr.Zero));
                return;
            }

            Check(status);
            SecKeychainItemFreeContent(IntPtr.Zero, data);
            try
            {
                Check(SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)p.Length, p));
            }
            finally
            {
                CFRelease(item);
            }
        }
        finally
        {
            Array.Clear(p);
        }
    }

    public override void Delete(string service, string account)
    {
        var (s, a) = (Encoding.UTF8.GetBytes(service), Encoding.UTF8.GetBytes(account));
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)s.Length, s, (uint)a.Length, a, out _, out var data, out var item);
        if (status == ItemNotFound)
        {
            return;
        }

        Check(status);
        SecKeychainItemFreeContent(IntPtr.Zero, data);
        try
        {
            Check(SecKeychainItemDelete(item));
        }
        finally
        {
            CFRelease(item);
        }
    }

    private static void Check(int status)
    {
        if (status != 0)
        {
            throw new CredentialStoreException($"macOS Keychain: error {status}");
        }
    }

    [LibraryImport(Security)]
    private static partial int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service, uint accountLength, byte[] account,
        uint passwordLength, byte[] password, IntPtr item);

    [LibraryImport(Security)]
    private static partial int SecKeychainFindGenericPassword(IntPtr keychains, uint serviceLength, byte[] service, uint accountLength, byte[] account,
        out uint passwordLength, out IntPtr password, out IntPtr item);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length, byte[] data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(IntPtr item);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(IntPtr item);
}

/// <summary>
/// The freedesktop Secret Service (GNOME Keyring, KWallet) through libsecret, loaded at runtime, so the program also
/// starts where libsecret isn't installed. Items carry the attributes <c>service</c> and <c>account</c>.
/// </summary>
internal sealed unsafe class SecretServiceStore : CredentialStore
{
    private readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int> _store;
    private readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, IntPtr> _lookup;
    private readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, int> _clear;
    private readonly delegate* unmanaged<IntPtr, void> _free;
    private readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr> _newTable;
    private readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr, int> _insert;
    private readonly delegate* unmanaged<IntPtr, void> _unref;
    private readonly delegate* unmanaged<IntPtr, void> _errorFree;
    private readonly IntPtr _strHash, _strEqual, _schema;

    private SecretServiceStore(IntPtr secret, IntPtr glib)
    {
        _store = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)NativeLibrary.GetExport(secret, "secret_password_storev_sync");
        _lookup = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, IntPtr>)NativeLibrary.GetExport(secret, "secret_password_lookupv_sync");
        _clear = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, int>)NativeLibrary.GetExport(secret, "secret_password_clearv_sync");
        _free = (delegate* unmanaged<IntPtr, void>)NativeLibrary.GetExport(secret, "secret_password_free");
        _newTable = (delegate* unmanaged<IntPtr, IntPtr, IntPtr>)NativeLibrary.GetExport(glib, "g_hash_table_new");
        _insert = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, int>)NativeLibrary.GetExport(glib, "g_hash_table_insert");
        _unref = (delegate* unmanaged<IntPtr, void>)NativeLibrary.GetExport(glib, "g_hash_table_unref");
        _errorFree = (delegate* unmanaged<IntPtr, void>)NativeLibrary.GetExport(glib, "g_error_free");
        _strHash = NativeLibrary.GetExport(glib, "g_str_hash");
        _strEqual = NativeLibrary.GetExport(glib, "g_str_equal");
        _schema = Schema();
    }

    public override string Name => "Secret Service (keyring)";

    /// <summary>Null when libsecret isn't installed or there is no session bus (SSH, containers).</summary>
    public static SecretServiceStore? TryCreate()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS"))
            || !NativeLibrary.TryLoad("libsecret-1.so.0", out var secret) || !NativeLibrary.TryLoad("libglib-2.0.so.0", out var glib))
        {
            return null;
        }

        try
        {
            return new SecretServiceStore(secret, glib);
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>A static SecretSchema { name, flags, attributes[32] { name, type }, reserved... } with service and account.</summary>
    private static IntPtr Schema()
    {
        const int size = 8 + 8 + (32 * 16) + 8 + (7 * 8);
        var schema = (byte*)NativeMemory.AllocZeroed(size);   // lives as long as the process
        *(IntPtr*)schema = Marshal.StringToCoTaskMemUTF8("io.github.dapplo.simple-architecture-mcp");
        *(IntPtr*)(schema + 16) = Marshal.StringToCoTaskMemUTF8("service");
        *(IntPtr*)(schema + 32) = Marshal.StringToCoTaskMemUTF8("account");
        return (IntPtr)schema;   // flags 0 = NONE; attribute types 0 = STRING; the next name is NULL
    }

    public override string? Read(string service, string account) => WithAttributes(service, account, table =>
    {
        IntPtr error = IntPtr.Zero;
        var value = _lookup(_schema, table, IntPtr.Zero, &error);
        Check(error);
        if (value == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(value);
        }
        finally
        {
            _free(value);
        }
    });

    public override void Write(string service, string account, string secret) => WithAttributes(service, account, table =>
    {
        var label = Marshal.StringToCoTaskMemUTF8($"simple-architecture-mcp {service} ({account})");
        var password = Marshal.StringToCoTaskMemUTF8(secret);
        try
        {
            IntPtr error = IntPtr.Zero;
            _store(_schema, table, IntPtr.Zero, label, password, IntPtr.Zero, &error);
            Check(error);
            return (string?)null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(label);
            NativeMemory.Clear((void*)password, (nuint)Encoding.UTF8.GetByteCount(secret));
            Marshal.FreeCoTaskMem(password);
        }
    });

    public override void Delete(string service, string account) => WithAttributes(service, account, table =>
    {
        IntPtr error = IntPtr.Zero;
        _clear(_schema, table, IntPtr.Zero, &error);
        Check(error);
        return (string?)null;
    });

    private string? WithAttributes(string service, string account, Func<IntPtr, string?> action)
    {
        var keyService = Marshal.StringToCoTaskMemUTF8("service");
        var keyAccount = Marshal.StringToCoTaskMemUTF8("account");
        var valueService = Marshal.StringToCoTaskMemUTF8(service);
        var valueAccount = Marshal.StringToCoTaskMemUTF8(account);
        var table = _newTable(_strHash, _strEqual);
        try
        {
            _insert(table, keyService, valueService);
            _insert(table, keyAccount, valueAccount);
            return action(table);
        }
        finally
        {
            _unref(table);   // keys and values are ours (no destroy functions)
            Marshal.FreeCoTaskMem(keyService);
            Marshal.FreeCoTaskMem(keyAccount);
            Marshal.FreeCoTaskMem(valueService);
            Marshal.FreeCoTaskMem(valueAccount);
        }
    }

    /// <summary>GError { GQuark domain; gint code; gchar *message; }</summary>
    private void Check(IntPtr error)
    {
        if (error == IntPtr.Zero)
        {
            return;
        }

        var message = Marshal.PtrToStringUTF8(*(IntPtr*)((byte*)error + 8)) ?? "unknown error";
        _errorFree(error);
        throw new CredentialStoreException($"Secret Service: {message}");
    }
}
