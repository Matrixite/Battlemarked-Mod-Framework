using System.Text.Json;

namespace Battlemarked.ModFramework;

// Saved choices contain only the framework's hashed saved-character key
// and registered card identities. Repeated cards are intentional deck slots.
internal sealed class StartingDeckCard
{
    public StartingDeckCard() { }
    public string CardId { get; set; }
    public string CardGuid { get; set; }
    public string Name { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => CardId + " | " + CardGuid;
}
internal sealed class StartingDeckAssignment
{
    public StartingDeckAssignment() { }
    public string CharacterKey { get; set; }
    public string HeroName { get; set; }
    public StartingDeckCard[] Cards { get; set; }
}

internal sealed class StartingDeckStore
{
    internal const int MaxCards = 30, MaxEntries = 64;
    private const int MaxBytes = 2 * 1024 * 1024;
    private readonly string path;
    private Dictionary<string, StartingDeckAssignment> entries = new(StringComparer.Ordinal);

    internal StartingDeckStore(string path)
    {
        this.path = path;
        if (!File.Exists(path)) return;
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Starting decks file too large.");
        var saved = JsonSerializer.Deserialize<StartingDeckAssignment[]>(File.ReadAllBytes(path));
        if (saved == null || saved.Length > MaxEntries) throw new InvalidDataException("Invalid starting decks file.");
        foreach (var item in saved)
        {
            Validate(item);
            if (!entries.TryAdd(item.CharacterKey, item)) throw new InvalidDataException("Duplicate starting deck.");
        }
    }

    internal static bool ValidText(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256;
    internal static bool ValidCard(StartingDeckCard card) => card != null && ValidText(card.CardId) && ValidText(card.CardGuid) && ValidText(card.Name);
    private static void Validate(StartingDeckAssignment item)
    {
        if (item == null || item.CharacterKey == null || item.CharacterKey.Length != 64 ||
            !ValidText(item.HeroName) || item.Cards == null || item.Cards.Length < 1 || item.Cards.Length > MaxCards)
            throw new InvalidDataException("Invalid starting deck assignment.");
        foreach (char ch in item.CharacterKey)
            if (!(ch >= '0' && ch <= '9') && !(ch >= 'A' && ch <= 'F'))
                throw new InvalidDataException("Invalid saved character key.");
        foreach (var card in item.Cards)
            if (!ValidCard(card)) throw new InvalidDataException("Invalid starting card identity.");
    }

    private static StartingDeckAssignment Copy(StartingDeckAssignment item)
    {
        var cards = new StartingDeckCard[item.Cards.Length];
        for (int i = 0; i < cards.Length; i++)
        {
            var card = item.Cards[i];
            cards[i] = new StartingDeckCard { CardId = card.CardId, CardGuid = card.CardGuid, Name = card.Name };
        }
        return new StartingDeckAssignment { CharacterKey = item.CharacterKey, HeroName = item.HeroName, Cards = cards };
    }
    internal StartingDeckAssignment Get(string key) =>
        key != null && entries.TryGetValue(key, out var item) ? Copy(item) : null;
    internal List<StartingDeckAssignment> List()
    {
        var result = new List<StartingDeckAssignment>();
        foreach (var item in entries.Values) result.Add(Copy(item));
        return result;
    }
    internal void Set(StartingDeckAssignment item)
    {
        Validate(item);
        var next = new Dictionary<string, StartingDeckAssignment>(entries, StringComparer.Ordinal);
        next[item.CharacterKey] = Copy(item);
        Save(next);
    }
    internal void Clear(string key)
    {
        if (key == null) return;
        var next = new Dictionary<string, StartingDeckAssignment>(entries, StringComparer.Ordinal);
        if (next.Remove(key)) Save(next);
    }
    private void Save(Dictionary<string, StartingDeckAssignment> next)
    {
        if (next.Count > MaxEntries) throw new InvalidDataException("Too many saved starting decks.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new List<StartingDeckAssignment>(next.Values));
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Starting decks file too large.");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
            entries = next;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
