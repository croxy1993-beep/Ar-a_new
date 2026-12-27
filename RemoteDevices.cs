using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aria;

public sealed record PairedDevice(string Id, string Name, string Hash, DateTime Created);

/// <summary>
/// Eşleşmiş telefonlar. QR kodu tek kullanımlık, 10 dakikalık bir eşleştirme kodu taşır; her telefon kendi anahtarını alır
/// ve tek tek kaldırılabilir. Diskte yalnızca anahtarların özeti durur.
/// </summary>
public sealed class RemoteDevices
{
    public const int Max = 10;
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    readonly string? _file;
    readonly Func<DateTime> _now;
    readonly object _lock = new();
    readonly List<PairedDevice> _list = new();
    string _code = "";
    DateTime _codeUntil;
    /// <summary>Liste ya da kod değişti (arayüz QR'ı yenilesin).</summary>
    public event Action? Changed;

    public RemoteDevices(string? file = null, Func<DateTime>? now = null)
    {
        _file = file;
        _now = now ?? (() => DateTime.UtcNow);
        if (file is null || !File.Exists(file)) return;
        try { _list = JsonSerializer.Deserialize<List<PairedDevice>>(File.ReadAllText(file)) ?? new(); }
        catch (JsonException) { /* okunamayan liste: hiçbir telefon kabul edilmez, yeniden eşleştirilir */ }
    }

    static string Random(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();
    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    public bool CodeAlive { get { lock (_lock) return _code.Length > 0 && _now() < _codeUntil; } }

    /// <summary>Geçerli kod varsa onu, yoksa yenisini verir.</summary>
    public string PairingCode()
    {
        lock (_lock)
        {
            if (_code.Length == 0 || _now() >= _codeUntil) { _code = Random(16); _codeUntil = _now() + CodeLife; }
            return _code;
        }
    }

    public (string token, PairedDevice device)? Pair(string code, string name, string oldToken = "")
    {
        (string, PairedDevice) result;
        lock (_lock)
        {
            if (!CodeAlive || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(_code))) return null;
            if (oldToken.Length > 0) { var h = Hash(oldToken); _list.RemoveAll(d => d.Hash == h); }
            if (_list.Count >= Max) return null;
            _code = ""; // tek kullanımlık
            name = new string(name.Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
            var token = Random(32);
            var device = new PairedDevice(Random(4), name.Length == 0 ? "Telefon" : name, Hash(token), _now());
            _list.Add(device);
            Save();
            result = (token, device);
        }
        Changed?.Invoke();
        return result;
    }

    public PairedDevice? Authenticate(string token)
    {
        if (token.Length == 0) return null;
        var h = Hash(token);
        lock (_lock) return _list.FirstOrDefault(d => d.Hash == h);
    }

    public PairedDevice? Find(string id) { lock (_lock) return _list.FirstOrDefault(d => d.Id == id); }
    public IReadOnlyList<PairedDevice> List() { lock (_lock) return _list.ToList(); }

    public void Remove(string id)
    {
        lock (_lock) { _list.RemoveAll(d => d.Id == id); Save(); }
        Changed?.Invoke();
    }

    public void RemoveAll()
    {
        lock (_lock) { _list.Clear(); _code = ""; Save(); }
        Changed?.Invoke();
    }

    void Save()
    {
        if (_file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_list));
        File.Move(tmp, _file, true);
    }
}
