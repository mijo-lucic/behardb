using System.Runtime.Versioning;
using BeharDB.Storage;

namespace BeharDB.Core.Tests;

/// <summary>A test for one system; skipped on the others.</summary>
public sealed class OnlyOnFactAttribute : FactAttribute
{
    public OnlyOnFactAttribute(string system)
    {
        if (!OperatingSystem.IsOSPlatform(system))
        {
            Skip = $"Runs on {system} only.";
        }
    }
}

/// <summary>Needs a Linux desktop session with a keyring; skipped elsewhere, as in a container or WSL.</summary>
public sealed class LinuxKeyringFactAttribute : FactAttribute
{
    public LinuxKeyringFactAttribute()
    {
        if (!OperatingSystem.IsLinux() || !LibSecretSecretStore.IsAvailable())
        {
            Skip = "Needs a Linux session with a keyring (Secret Service).";
        }
    }
}

/// <summary>Each system keeps passwords its own way; every store keeps them out of the profiles.</summary>
public sealed class SecretStoreTests : IDisposable
{
    private const string Secret = "s3cret-välue";

    private readonly string _directory = Directory.CreateTempSubdirectory("behardb-tests-").FullName;

    // A key of its own, so a test never touches a real connection's password in the keychain or keyring.
    private readonly string _key = $"test-{Guid.NewGuid():N}";

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private void RoundTrip(Func<ISecretStore> open)
    {
        try
        {
            open().Set(_key, "first");
            open().Set(_key, Secret);

            Assert.Equal(Secret, open().Get(_key));
            Assert.Null(open().Get(_key + "-other"));
        }
        finally
        {
            open().Remove(_key);
        }
        Assert.Null(open().Get(_key));
        open().Remove(_key); // removing what is gone is no error
    }

    [OnlyOnFact("windows")]
    [SupportedOSPlatform("windows")]
    public void Windows_keeps_passwords_encrypted_with_dpapi()
    {
        RoundTrip(() => new DpapiSecretStore(_directory));
        new DpapiSecretStore(_directory).Set(_key, Secret);
        Assert.DoesNotContain(Secret, File.ReadAllText(Path.Combine(_directory, "secrets.json")));
        Assert.IsType<DpapiSecretStore>(SecretStores.ForThisSystem(_directory));
    }

    [OnlyOnFact("macos")]
    [SupportedOSPlatform("macos")]
    public void Mac_keeps_passwords_in_the_keychain()
    {
        RoundTrip(() => new KeychainSecretStore());
        Assert.IsType<KeychainSecretStore>(SecretStores.ForThisSystem(_directory));
        Assert.False(File.Exists(Path.Combine(_directory, "secrets.json")));
    }

    [LinuxKeyringFact]
    [SupportedOSPlatform("linux")]
    public void Linux_keeps_passwords_in_the_keyring()
    {
        RoundTrip(() => new LibSecretSecretStore());
        Assert.IsType<LibSecretSecretStore>(SecretStores.ForThisSystem(_directory));
    }

    [OnlyOnFact("linux")]
    [UnsupportedOSPlatform("windows")]
    public void Without_a_keyring_linux_keeps_passwords_in_a_file_only_the_user_can_read()
    {
        RoundTrip(() => new UserOnlyFileSecretStore(_directory));

        new UserOnlyFileSecretStore(_directory).Set(_key, Secret);
        string path = Path.Combine(_directory, "secrets.json");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.False(File.Exists(path + ".tmp"));
    }
}
