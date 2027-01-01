using static YxDraw.ShareCodec;

namespace YxDraw;

// Only the host writes live_targets.json. The game sends a small batch of
// unacknowledged clicks so even several clicks between two polls are applied once.
internal sealed class Planning(Files files, Catalog catalog)
{
    public bool Enabled { get; private set; } = ReadSetting(files);
    string session = "", match = "";
    int acknowledged;
    string? published, pending;
    readonly Dictionary<int,string> names = [];

    static bool ReadSetting(Files files)
    {
        try { return files.Load("planning.json").Bool() == true; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    public void SetEnabled(bool enabled)
    {
        files.Write("planning.json", enabled);
        Enabled = enabled;
    }

    string Match(JsonObject raw) =>
        Enabled && raw["connected"].Bool() == true ? raw["begin_ts"]?.ToString() ?? "" : "";

    public void Bind(JsonObject raw)
    {
        string next = Match(raw);
        if (match != next)
        {
            match = next;
            session = match == "" ? "" : match + ":" + Guid.NewGuid().ToString("N");
            acknowledged = 0;
        }
        names.Clear();
        if (session == "") return;
        foreach (string field in new[] { "pool_catalog", "extra_meta", "hand_cards" })
            if (raw[field] is JsonArray rows)
                foreach (var row in rows.OfType<JsonObject>())
                    if (row["id"].Number() is int id && row["name"].Text() is { Length: > 0 } name)
                        names[id] = name;
    }

    bool Matches(JsonNode? item, int id, string name) =>
        (id > 0 && item.Number() == id) ||
        (item.Text() is string s && catalog.Key(ParseTarget(s).Name) == catalog.Key(name));

    // Explicit edits from the sidebar merge with the latest in-game changes.
    public void Edit(JsonArray targets, int id, string name, int? count)
    {
        int at = targets.Count;
        for (int i = targets.Count - 1; i >= 0; i--)
            if (Matches(targets[i], id, name))
            {
                targets.RemoveAt(i);
                at = i;
            }
        if (count != null)
            targets.Insert(at, count > 0 ? $"{name}*{count}" : name);
    }

    public void Receive(JsonObject? nextSnapshot)
    {
        if (session == "" || (nextSnapshot != null && Match(nextSnapshot) != match) ||
            !File.Exists(files.FileName("live_clicks.txt"))) return;
        // Allow the game to replace the batch while the host holds the old file.
        var lines = Encoding.UTF8.GetString(files.Read("live_clicks.txt") ?? []).Split('\n');
        if (lines.Length < 3 || lines[0] != session || !int.TryParse(lines[1], out int start) ||
            start < 0 || start > acknowledged || acknowledged - start >= lines.Length - 2) return;
        var targets = files.Load("live_targets.json")?.AsArray() ?? [];
        for (int i = 2 + acknowledged - start; i < lines.Length; i++)
        {
            if (!int.TryParse(lines[i], out int id) || id <= 0) continue;
            var name = names.GetValueOrDefault(id) ?? catalog.Name(id);
            if (string.IsNullOrEmpty(name)) continue;
            bool remove = targets.Any(t => Matches(t, id, name));
            if (remove || targets.Count < 512) Edit(targets, id, name, remove ? null : 0);
        }
        targets = Selection(targets,true);
        files.Write("live_targets.json", targets);
        // The target edit is committed. A blocked acknowledgement must never
        // cause it to be applied again, even when two toggles cancel out.
        acknowledged = start + lines.Length - 2;
        Stage(targets);
    }

    public void Stage(JsonArray targets)
    {
        var text = new StringBuilder(session);
        if (session != "")
        {
            text.Append('\n').Append(acknowledged);
            HashSet<int> ids = [];
            HashSet<string> keys = [];
            foreach (var item in targets)
                if (item.Number() is int id) ids.Add(id);
                else if (item.Text() is string name) keys.Add(catalog.Key(ParseTarget(name).Name));
            foreach (var (id,name) in names)
                if (ids.Contains(id) || keys.Contains(catalog.Key(name))) text.Append('\n').Append(id);
        }
        string state = text.ToString();
        pending = state == published ? null : state;
    }

    public void Flush()
    {
        if (pending == null) return;
        try
        {
            files.WriteBytes("live_plan.txt", Encoding.UTF8.GetBytes(pending), retries: 0);
            published = pending;
            pending = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Retry the latest state on the next poll without blocking the API.
        }
    }
}
