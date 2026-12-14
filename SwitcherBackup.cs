using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NSec.Cryptography;

namespace CodexAccounts;

// Only the Full Encrypted File explicitly selected by the user. No account discovery or network calls.
internal static partial class SwitcherFormat
{
    internal sealed record Batch(List<Profile> Profiles, int Duplicates, int Skipped, int Current)
    {
        internal int Total => Profiles.Count + Duplicates + Skipped;
    }

    private static InvalidDataException BadBackup() =>
        new("Не удалось прочитать файл. Выбери свежий экспорт Full Encrypted File (.cswf) из Codex Switcher.");

    internal static Batch Read(string path, IReadOnlyList<Profile> saved, byte[]? live)
    {
        if (!string.Equals(Path.GetExtension(path), ".cswf", StringComparison.OrdinalIgnoreCase)) throw BadBackup();
        using var file = File.OpenRead(path);
        if (file.Length is <= 61 or > 8388608) throw BadBackup();
        byte[] source = new byte[file.Length];
        file.ReadExactly(source);
        if (!source.AsSpan(0, 5).SequenceEqual("CSWF\u0001"u8)) throw BadBackup();
        byte[] keyBytes = Rfc2898DeriveBytes.Pbkdf2(FormatLabel, source.AsSpan(5,16), 210000, HashAlgorithmName.SHA256, 32);
        byte[]? compressed = null;
        byte[] json = new byte[2097153];
        try
        {
            var algorithm = AeadAlgorithm.XChaCha20Poly1305;
            using var key = Key.Import(algorithm, keyBytes, KeyBlobFormat.RawSymmetricKey);
            compressed = algorithm.Decrypt(key, source.AsSpan(21,24), default, source.AsSpan(45));
            if (compressed is null) throw BadBackup();
            using var zip = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
            int length = zip.ReadAtLeast(json, json.Length, throwOnEndOfStream: false);
            if (length == json.Length) throw BadBackup();
            using var doc = JsonDocument.Parse(json.AsMemory(0, length));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("accounts", out var accounts)
                || accounts.ValueKind != JsonValueKind.Array) throw BadBackup();
            return Plan(accounts, saved, live);
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or InvalidDataException or ArgumentException)
        { throw BadBackup(); }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            if (compressed != null) CryptographicOperations.ZeroMemory(compressed);
            CryptographicOperations.ZeroMemory(json);
        }
    }

    private static string Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Chat(string type) => type.Replace("_","").Equals("chatgpt", StringComparison.OrdinalIgnoreCase);

    private static Batch Plan(JsonElement accounts, IReadOnlyList<Profile> saved, byte[]? live)
    {
        var ids = saved.Select(p => p.Identity.Id).ToHashSet(StringComparer.Ordinal);
        Identity? current = null;
        try { if (live != null) current = Identity.Read(live); }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidDataException) { }
        List<Profile> profiles = [];
        int duplicate = 0, skipped = 0, currentCount = 0;
        foreach (var item in accounts.EnumerateArray())
        {
            if (!Chat(Field(item, "auth_mode")) || !item.TryGetProperty("auth_data", out var data) ||
                !Chat(Field(data, "type"))) { skipped++; continue; }
            try
            {
                string account = Field(data, "account_id");
                var auth = JsonSerializer.SerializeToUtf8Bytes(new {
                    auth_mode = "chatgpt",
                    tokens = new {
                        id_token = Field(data, "id_token"), access_token = Field(data, "access_token"),
                        refresh_token = Field(data, "refresh_token"), account_id = account.Length == 0 ? null : account
                    }
                });
                var identity = Identity.Read(auth);
                if (!ids.Add(identity.Id)) { duplicate++; continue; }
                if (current != null && identity.Id == current.Id)
                {
                    auth = live!;
                    identity = current;
                    currentCount++;
                }
                var name = new string(Field(item, "name").Where(c => !char.IsControl(c)).Take(72).ToArray()).Trim();
                if (name.Length == 0) name = identity.Email.Split('@')[0];
                profiles.Add(new(identity, name.Length == 0 ? "Аккаунт ChatGPT" : name, auth, DateTimeOffset.Now));
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException) { skipped++; }
        }
        return new(profiles, duplicate, skipped, currentCount);
    }
}
