using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using JellyfinDiscordAuth;
using JellyfinDiscordAuth.Configuration;
using JellyfinDiscordAuth.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Cryptography;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;

// ---------------------------------------------------------------------------
// Simulation of a fresh Discord signup against the real DiscordUserSyncService.
// The fake user manager starts every new user with Jellyfin's creation
// defaults (AddDefaultPermissions => EnableAllFolders=true), which is exactly
// the state that left coffee/gracey with all-library access in production.
// ---------------------------------------------------------------------------

var failures = new List<string>();

void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what);
    if (!ok) failures.Add(what);
}

bool Perm(User u, PermissionKind k) => u.Permissions.FirstOrDefault(p => p.Kind == k)?.Value ?? false;
string[] Folders(User u) => u.GetPreference(PreferenceKind.EnabledFolders);

var tempDir = Path.Combine(Path.GetTempPath(), "discord-sim-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempDir);

var plugin = new DiscordAuthPlugin(
    DispatchProxy.Create<IApplicationPaths, StringProxy>(),
    DispatchProxy.Create<IXmlSerializer, DefaultProxy>(),
    NullLogger<DiscordAuthPlugin>.Instance);

var config = new PluginConfiguration
{
    ServerUrl = "https://jellyfin.example.com",
    ClientId = "111111111111111111",
    ServerId = "222222222222222222",
    AdminRoleId = "333333333333333333",
    LibraryRoleMappings = new List<LibraryRoleMapping>
    {
        // Live production mappings (all UseDefaultAssign=false).
        new() { LibraryId = "11111111-1111-1111-1111-111111111101", RoleId = "333333333333333333" },
        new() { LibraryId = "11111111-1111-1111-1111-111111111102", RoleId = "333333333333333333" },
        new() { LibraryId = "11111111-1111-1111-1111-111111111103", RoleId = "333333333333333333" },
        new() { LibraryId = "11111111-1111-1111-1111-111111111104", RoleId = "444444444444444444" },
        new() { LibraryId = "11111111-1111-1111-1111-111111111106", RoleId = "555555555555555555" },
        new() { LibraryId = "11111111-1111-1111-1111-111111111105", RoleId = "444444444444444444" },
    },
    DiscordUserData = new SerializableDictionary<Guid, DiscordUser>(),
};
// BasePlugin.Configuration has a non-public setter; inject the test config via reflection.
typeof(DiscordAuthPlugin).GetProperty("Configuration")!.SetValue(plugin, config);

var userStore = new FakeUserStore();
var userManager = DispatchProxy.Create<IUserManager, UserManagerProxy>();
UserManagerProxy.Bind(userManager, userStore);

var libraries = new List<VirtualFolderInfo>
{
    new() { Name = "Movies", ItemId = "11111111-1111-1111-1111-111111111101" },
    new() { Name = "TV", ItemId = "11111111-1111-1111-1111-111111111102" },
    new() { Name = "Anime", ItemId = "11111111-1111-1111-1111-111111111103" },
    new() { Name = "Family", ItemId = "11111111-1111-1111-1111-111111111104" },
    new() { Name = "Classics", ItemId = "11111111-1111-1111-1111-111111111106" },
    new() { Name = "Kids", ItemId = "11111111-1111-1111-1111-111111111105" },
};
var libraryManager = DispatchProxy.Create<ILibraryManager, LibraryManagerProxy>();
LibraryManagerProxy.Bind(libraryManager, libraries);

var sync = new DiscordUserSyncService(userManager, libraryManager, NullLogger<DiscordUserSyncService>.Instance);

async Task<User> NewSignup(string jellyfinName, string discordId, params DiscordRoleInfo[] roles)
{
    // Persist the Discord link BEFORE syncing, as the OAuth flow does.
    var user = await userStore.CreateUserAsync(jellyfinName);
    config.DiscordUserData[user.Id] = new DiscordUser { Id = discordId, Username = jellyfinName, Global_name = jellyfinName };
    await sync.ApplyDiscordRolesAsync(user, roles);
    return user;
}

// 1. Non-admin mapped role (Captain Cobvious case): exactly the two mapped libraries.
Console.WriteLine("Case 1: new signup, mapped non-admin role");
var u1 = await NewSignup("captain", "1001", new DiscordRoleInfo("444444444444444444", "Family Fans"));
Check(Perm(u1, PermissionKind.EnableAllFolders) == false, "EnableAllFolders=false (not creation default)");
Check(Perm(u1, PermissionKind.IsAdministrator) == false, "not admin");
Check(Perm(u1, PermissionKind.IsDisabled) == false, "not disabled");
var f1 = Folders(u1).Select(Guid.Parse).ToHashSet();
Check(f1.SetEquals(new[]
{
    Guid.Parse("11111111-1111-1111-1111-111111111104"),
    Guid.Parse("11111111-1111-1111-1111-111111111105"),
}), "EnabledFolders = exactly the two libraries mapped to the role");

// 2. Admin role: all libraries, admin.
Console.WriteLine("Case 2: new signup, admin role");
var u2 = await NewSignup("adminfan", "1002", new DiscordRoleInfo("333333333333333333", "Admin"));
Check(Perm(u2, PermissionKind.IsAdministrator) == true, "admin");
Check(Perm(u2, PermissionKind.EnableAllFolders) == true, "EnableAllFolders=true");
Check(Folders(u2).Length == 0, "EnabledFolders empty (all access)");

// 3. Unmapped role only: deny-by-default (the coffee/gracey failure mode).
Console.WriteLine("Case 3: new signup, unmapped role only");
var u3 = await NewSignup("newbie", "1003", new DiscordRoleInfo("999999999999999999", "Random"));
Check(Perm(u3, PermissionKind.EnableAllFolders) == false, "EnableAllFolders=false");
Check(Folders(u3).Length == 0, "EnabledFolders empty");
Check(Perm(u3, PermissionKind.IsDisabled) == false, "not disabled");

// 4. No roles beyond @everyone: disabled.
Console.WriteLine("Case 4: new signup, no roles");
var u4 = await NewSignup("noroles", "1004");
Check(Perm(u4, PermissionKind.IsDisabled) == true, "IsDisabled=true");

// 5. Stale link pruning: link points at a deleted Jellyfin user.
Console.WriteLine("Case 5: stale Discord link");
var orphan = Guid.NewGuid();
config.DiscordUserData[orphan] = new DiscordUser { Id = "1005", Username = "ghost", Global_name = "ghost" };
var resolved = sync.ResolveUserByDiscordId("1005");
Check(resolved == null, "ResolveUserByDiscordId returns null for orphan");
Check(!config.DiscordUserData.ContainsKey(orphan), "stale link pruned");

// 6. Name-fallback when no mappings exist.
Console.WriteLine("Case 6: no mappings, role-name match");
var savedMappings = config.LibraryRoleMappings;
config.LibraryRoleMappings = new List<LibraryRoleMapping>();
var u6 = await NewSignup("namematch", "1006", new DiscordRoleInfo("4242", "Movies"));
var f6 = Folders(u6).Select(Guid.Parse).ToHashSet();
Check(f6.SetEquals(new[] { Guid.Parse("11111111-1111-1111-1111-111111111101") }), "role name 'Movies' grants Movies only");
config.LibraryRoleMappings = savedMappings;

// 7. Admin linking: status, validation, and unlink (no live Discord here, so
//    the REST-dependent path is expected to fail gracefully).
Console.WriteLine("Case 7: admin link status + validation");
var botService = new DiscordBotService(NullLogger<DiscordBotService>.Instance, sync);
var oauthService = new DiscordOAuthService(
    userManager,
    DispatchProxy.Create<ISessionManager, DefaultProxy>(),
    DispatchProxy.Create<ICryptoProvider, DefaultProxy>(),
    DispatchProxy.Create<IProviderManager, DefaultProxy>(),
    DispatchProxy.Create<IServerConfigurationManager, DefaultProxy>(),
    botService,
    sync,
    new DiscordAuthSessionService(NullLogger<DiscordAuthSessionService>.Instance),
    DispatchProxy.Create<IHttpClientFactory, DefaultProxy>(),
    NullLogger<DiscordOAuthService>.Instance);
var adminLink = new DiscordAdminLinkService(userManager, oauthService, sync, NullLogger<DiscordAdminLinkService>.Instance);

var status = adminLink.GetLinkStatus();
Check(status.Count == 5, "link status lists all five simulated users");
Check(status.First(s => s.UserId == u1.Id).LinkedDiscordId == "1001", "linked user shows Discord ID");
Check(status.First(s => s.UserId == u4.Id).LinkedDiscordId == "1004", "disabled user still shows link");

var badUser = await adminLink.LinkUserAsync(Guid.NewGuid(), "123456");
Check(!badUser.Success, "link rejects unknown Jellyfin user");
var badId = await adminLink.LinkUserAsync(u2.Id, "not-a-number");
Check(!badId.Success, "link rejects non-numeric Discord ID");
var dup = await adminLink.LinkUserAsync(u2.Id, "1001");
Check(!dup.Success, "link rejects Discord ID already linked to another user");
var notMember = await adminLink.LinkUserAsync(u2.Id, "987654321");
Check(!notMember.Success, "link fails gracefully when Discord lookup unavailable");

var unlinkedUser = await userStore.CreateUserAsync("neverlinked");
var unlinkMissing = adminLink.UnlinkUserAsync(unlinkedUser.Id);
Check(!unlinkMissing.Success, "unlink rejects account with no link");
var unlink = adminLink.UnlinkUserAsync(u1.Id);
Check(unlink.Success, "unlink removes the link");
Check(!config.DiscordUserData.ContainsKey(u1.Id), "link removed from config data");

// 8. Sync failure propagates as false so callers can fail closed.
Console.WriteLine("Case 8: sync failure propagation");
var syncUser = await userStore.CreateUserAsync("syncfail");
userStore.FailNextUpdate = true;
var syncFailed = await sync.ApplyDiscordRolesAsync(syncUser, new[] { new DiscordRoleInfo("444444444444444444", "Family Fans") });
Check(!syncFailed, "sync returns false when UpdateUserAsync throws");
var syncOk = await sync.ApplyDiscordRolesAsync(syncUser, new[] { new DiscordRoleInfo("444444444444444444", "Family Fans") });
Check(syncOk, "sync returns true on success");

// 9. No name-based adoption: a Discord login whose display name matches an
// existing password-provider account must create a new account instead of
// adopting the victim's, and a later login via the saved link returns the
// same account (renamed as needed).
Console.WriteLine("Case 9: no name-based account adoption");
var oauthService2 = new DiscordOAuthService(
    userManager,
    DispatchProxy.Create<ISessionManager, DefaultProxy>(),
    new TestCryptoProvider(),
    DispatchProxy.Create<IProviderManager, DefaultProxy>(),
    DispatchProxy.Create<IServerConfigurationManager, DefaultProxy>(),
    botService,
    sync,
    new DiscordAuthSessionService(NullLogger<DiscordAuthSessionService>.Instance),
    DispatchProxy.Create<IHttpClientFactory, DefaultProxy>(),
    NullLogger<DiscordOAuthService>.Instance);
var victim = await userStore.CreateUserAsync("alice");
victim.AuthenticationProviderId = "Jellyfin";
var attackerData = new DiscordUser { Id = "9999", Username = "attacker", Global_name = "alice" };
var adopted = await oauthService2.ResolveOrCreateUserAsync("alice", attackerData);
Check(adopted != null && adopted.Id != victim.Id, "display-name match does not adopt existing password account");
Check(adopted != null && adopted.AuthenticationProviderId == typeof(DiscordAuthenticationProvider).FullName,
    "new account carries the Discord provider");
if (adopted != null)
{
    config.DiscordUserData[adopted.Id] = attackerData;
    var renamed = await oauthService2.ResolveOrCreateUserAsync("alice-renamed",
        new DiscordUser { Id = "9999", Username = "attacker", Global_name = "alice-renamed" });
    Check(renamed != null && renamed.Id == adopted.Id && renamed.Username == "alice-renamed",
        "linked login returns the same account, renamed");
}

// 10. Guild events must only affect the configured Discord server.
Console.WriteLine("Case 10: configured guild filtering");
Check(DiscordBotService.IsConfiguredGuild("222222222222222222", 222222222222222222UL),
    "configured guild is accepted");
Check(!DiscordBotService.IsConfiguredGuild("222222222222222222", 333333333333333333UL),
    "other guild is rejected");
Check(!DiscordBotService.IsConfiguredGuild("", 222222222222222222UL),
    "blank Server ID is rejected");
Check(!DiscordBotService.IsConfiguredGuild("not-a-number", 222222222222222222UL),
    "invalid Server ID is rejected");

// 11. Discord link storage must tolerate concurrent login/link/unlink activity.
Console.WriteLine("Case 11: concurrent Discord link access");
const int WorkerCount = 8;
const int Iterations = 1000;
var expectedLinkCount = WorkerCount * (Iterations - ((Iterations + 2) / 3));
var concurrentLinks = new SerializableDictionary<Guid, DiscordUser>();
Exception? concurrentError = null;
try
{
    var workers = Enumerable.Range(0, WorkerCount).Select(worker => Task.Run(() =>
    {
        for (var i = 0; i < Iterations; i++)
        {
            var key = Guid.NewGuid();
            concurrentLinks[key] = new DiscordUser { Id = "test", Username = "test" };
            _ = concurrentLinks.Values.ToList();
            if (i % 3 == 0)
            {
                concurrentLinks.Remove(key);
            }

            _ = concurrentLinks.Keys.ToList();
        }
    })).ToArray();
    await Task.WhenAll(workers);
}
catch (Exception ex)
{
    concurrentError = ex;
}

Check(concurrentError == null, "concurrent link updates do not throw");
Check(concurrentLinks.Count == expectedLinkCount,
    $"concurrent link updates preserve count (expected {expectedLinkCount}, actual {concurrentLinks.Count})");

// 12. The synchronized dictionary must retain the predecessor XML format.
Console.WriteLine("Case 12: Discord link XML round-trip");
var xmlKey = Guid.NewGuid();
var xmlLinks = new SerializableDictionary<Guid, DiscordUser>
{
    [xmlKey] = new DiscordUser { Id = "1001", Username = "captain", Global_name = "Captain" },
};
var xmlSerializer = new System.Xml.Serialization.XmlSerializer(typeof(SerializableDictionary<Guid, DiscordUser>));
using var xmlWriter = new StringWriter();
xmlSerializer.Serialize(xmlWriter, xmlLinks);
using var xmlReader = new StringReader(xmlWriter.ToString());
var xmlRoundTrip = (SerializableDictionary<Guid, DiscordUser>)xmlSerializer.Deserialize(xmlReader)!;
Check(xmlRoundTrip.Count == 1 && xmlRoundTrip[xmlKey].Id == "1001",
    "XML round-trip preserves Discord links");

Console.WriteLine();
Console.WriteLine(failures.Count == 0
    ? "ALL SIMULATION CASES PASSED"
    : $"{failures.Count} FAILURE(S): {string.Join("; ", failures)}");
return failures.Count == 0 ? 0 : 1;

// ---------------------------------------------------------------------------
// Fakes
// ---------------------------------------------------------------------------

public sealed class FakeUserStore
{
    public readonly Dictionary<Guid, User> ById = new();
    public int UpdateCalls;
    public bool FailNextUpdate;

    public Task<User> CreateUserAsync(string name)
    {
        var user = new User(name, "Discord", "Discord") { Id = Guid.NewGuid() };
        user.AddDefaultPermissions();
        user.AddDefaultPreferences();
        ById[user.Id] = user;
        return Task.FromResult(user);
    }

    public User? GetUserById(Guid id) => ById.TryGetValue(id, out var u) ? u : null;
    public User? GetUserByName(string name) => ById.Values.FirstOrDefault(u => u.Username == name);
    public IEnumerable<User> GetUsers() => ById.Values.ToList();
}

public class UserManagerProxy : DispatchProxy
{
    private static FakeUserStore _store = null!;

    public static void Bind(IUserManager proxy, FakeUserStore store) => _store = store;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var name = method!.Name;
        if (name == "UpdateUserAsync")
        {
            _store.UpdateCalls++;
            if (_store.FailNextUpdate)
            {
                _store.FailNextUpdate = false;
                throw new InvalidOperationException("simulated DB failure");
            }

            return Task.CompletedTask;
        }

        return name switch
        {
            "GetUserById" => _store.GetUserById((Guid)args![0]!),
            "GetUserByName" => _store.GetUserByName((string)args![0]!),
            "GetUsers" => _store.GetUsers(),
            "CreateUserAsync" => _store.CreateUserAsync((string)args![0]!),
            _ => DefaultValue.Of(method.ReturnType),
        };
    }
}

public class LibraryManagerProxy : DispatchProxy
{
    private static List<VirtualFolderInfo> _libraries = null!;

    public static void Bind(ILibraryManager proxy, List<VirtualFolderInfo> libraries) => _libraries = libraries;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        return method!.Name switch
        {
            "GetVirtualFolders" => _libraries,
            _ => DefaultValue.Of(method.ReturnType),
        };
    }
}

/// <summary>Direct ICryptoProvider stub; DispatchProxy cannot intercept ReadOnlySpan members.</summary>
public sealed class TestCryptoProvider : ICryptoProvider
{
    public string DefaultHashMethod => "test";
    public PasswordHash CreatePasswordHash(ReadOnlySpan<char> password) => new PasswordHash("test", new byte[32]);
    public bool Verify(PasswordHash hash, ReadOnlySpan<char> password) => false;
    public byte[] GenerateSalt() => new byte[16];
    public byte[] GenerateSalt(int length) => new byte[length];
}

/// <summary>Returns a temp-dir path for every string property.</summary>
public class StringProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method!.ReturnType == typeof(string) ? Path.GetTempPath() : DefaultValue.Of(method.ReturnType);
}

/// <summary>Returns default values (CompletedTask for Task-returning methods).</summary>
public class DefaultProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => DefaultValue.Of(method!.ReturnType);
}

public static class DefaultValue
{
    public static object? Of(Type t)
    {
        if (t == typeof(void))
        {
            return null;
        }

        if (t == typeof(Task))
        {
            return Task.CompletedTask;
        }

        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var inner = t.GetGenericArguments()[0];
            var result = inner.IsValueType ? Activator.CreateInstance(inner) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult), BindingFlags.Public | BindingFlags.Static)!
                .MakeGenericMethod(inner).Invoke(null, new[] { result });
        }

        if (t.IsValueType)
        {
            return Activator.CreateInstance(t);
        }

        return null;
    }
}

public sealed class NullLogger<T> : ILogger<T>
{
    public static readonly NullLogger<T> Instance = new();
    public IDisposable? BeginScope<TState>(TState state) => null;
    public bool IsEnabled(LogLevel logLevel) => false;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
}
