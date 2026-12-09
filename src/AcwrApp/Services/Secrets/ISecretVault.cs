namespace AcwrApp.Services.Secrets;

/// <summary>A place the operating system keeps secrets encrypted for you: the macOS Keychain, a Linux keyring.</summary>
public interface ISecretVault
{
    /// <summary>How to describe it to you ("the macOS Keychain").</summary>
    string Name { get; }

    /// <summary>The stored secret, or null if there's none (or the vault isn't available).</summary>
    Task<string?> GetAsync();

    /// <summary>Stores (or replaces) the secret. False if the vault isn't available or refused.</summary>
    Task<bool> SetAsync(string secret);

    Task DeleteAsync();
}
