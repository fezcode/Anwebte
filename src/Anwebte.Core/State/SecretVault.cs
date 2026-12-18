using System.Security.Cryptography;
using System.Text.Json;

namespace Anwebte.Core.State;

/// <summary>Key → secret value store, encrypted at rest with an <see cref="ISecretProtector"/>.</summary>
public sealed class SecretVault
{
    readonly string _file;
    readonly ISecretProtector _protector;
    readonly Dictionary<string, string> _values;

    SecretVault(string file, ISecretProtector protector, Dictionary<string, string> values)
    {
        _file = file;
        _protector = protector;
        _values = values;
    }

    public IReadOnlyCollection<string> Keys => _values.Keys;

    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;

    /// <summary>Sets a value; null removes it.</summary>
    public void Set(string key, string? value)
    {
        if (value is null) _values.Remove(key);
        else _values[key] = value;
    }

    /// <summary>Removes every key starting with <paramref name="prefix"/>.</summary>
    public void RemovePrefix(string prefix)
    {
        foreach (var k in _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _values.Remove(k);
    }

    /// <summary>Moves every key under <paramref name="oldPrefix"/> to <paramref name="newPrefix"/>.</summary>
    public void RenamePrefix(string oldPrefix, string newPrefix)
    {
        foreach (var k in _values.Keys.Where(k => k.StartsWith(oldPrefix, StringComparison.Ordinal)).ToList())
        {
            _values[newPrefix + k[oldPrefix.Length..]] = _values[k];
            _values.Remove(k);
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(_values);
        var tmp = _file + ".tmp";
        File.WriteAllBytes(tmp, _protector.Protect(plain));
        File.Move(tmp, _file, overwrite: true);
    }

    public static SecretVault Load(string file, ISecretProtector protector)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(file))
        {
            try
            {
                var plain = protector.Unprotect(File.ReadAllBytes(file));
                values = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? values;
                values = new Dictionary<string, string>(values, StringComparer.Ordinal);
            }
            catch (Exception e) when (e is CryptographicException or JsonException or IOException)
            {
                File.Copy(file, file + ".bad", overwrite: true);
            }
        }
        return new SecretVault(file, protector, values);
    }
}
