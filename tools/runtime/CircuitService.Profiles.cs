using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitOS.Runtime;

internal sealed partial class CircuitService
{
    public JsonObject GetProfiles()
    {
        var profiles = _store.ListProfiles();
        return new JsonObject
        {
            ["ok"] = true,
            ["activeProfileId"] = _store.ActiveProfileId,
            ["profiles"] = new JsonArray(profiles.Select(p => ProfileObject(p, _store.ReadProfileData(p.Id, DataKeys.TwitchRewards))).ToArray())
        };
    }

    public ServiceResult InvokeProfileOperation(JsonObject request)
    {
        var operation = JsonUtil.String(request, "operation");
        switch (operation)
        {
            case "create":
            {
                var name = JsonUtil.String(request, "name").Trim();
                if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
                    return Error(["Profile name must be 1 to 80 characters."]);
                var id = GenerateProfileId(name);
                var starter = StarterProfileData(name);
                try { _store.CreateProfile(id, name); }
                catch (Exception ex) { return Error([ex.Message]); }
                try { _store.ImportProfileData(id, starter); }
                catch (Exception ex)
                {
                    try { _store.DeleteProfile(id); } catch { }
                    return Error([$"Could not set up the new profile: {ex.Message}"]);
                }
                return Ok(new JsonObject { ["ok"] = true, ["id"] = id, ["name"] = name });
            }

            case "switch":
            {
                var id = JsonUtil.String(request, "id");
                if (string.IsNullOrWhiteSpace(id)) return Error(["Profile id is required."]);
                try
                {
                    RecoverEmptyProfile(id);
                    _store.SwitchProfile(id);
                }
                catch (Exception ex) { return Error([ex.Message]); }
                return Ok(new JsonObject
                {
                    ["ok"] = true,
                    ["activeProfileId"] = _store.ActiveProfileId,
                    ["dataPath"] = DisplayDataPath
                });
            }

            case "rename":
            {
                var id = JsonUtil.String(request, "id");
                var name = JsonUtil.String(request, "name").Trim();
                if (string.IsNullOrWhiteSpace(id)) return Error(["Profile id is required."]);
                if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
                    return Error(["Profile name must be 1 to 80 characters."]);
                try { _store.RenameProfile(id, name); }
                catch (Exception ex) { return Error([ex.Message]); }
                return Ok(new JsonObject { ["ok"] = true, ["id"] = id, ["name"] = name });
            }

            case "delete":
            {
                var id = JsonUtil.String(request, "id");
                if (string.IsNullOrWhiteSpace(id)) return Error(["Profile id is required."]);
                try { _store.DeleteProfile(id); }
                catch (Exception ex) { return Error([ex.Message]); }
                return Ok(new JsonObject { ["ok"] = true, ["deletedId"] = id });
            }

            case "activate":
            {
                var id = JsonUtil.String(request, "id");
                if (string.IsNullOrWhiteSpace(id)) return Error(["Profile id is required."]);
                // A profile can only go live if its commands don't collide with another live profile.
                var target = _store.ReadProfileData(id, DataKeys.Profile);
                List<string> collisions = target is null ? [] : LiveProfileCollisions(target, id);
                if (collisions.Count > 0) return Error(collisions);
                try { _store.SetProfileActive(id, true); }
                catch (Exception ex) { return Error([ex.Message]); }
                return Ok(new JsonObject { ["ok"] = true, ["id"] = id, ["isLive"] = true });
            }

            case "deactivate":
            {
                var id = JsonUtil.String(request, "id");
                if (string.IsNullOrWhiteSpace(id)) return Error(["Profile id is required."]);
                try { _store.SetProfileActive(id, false); }
                catch (Exception ex) { return Error([ex.Message]); }
                return Ok(new JsonObject { ["ok"] = true, ["id"] = id, ["isLive"] = false });
            }

            default:
                return Error(["Unknown profile operation."]);
        }
    }

    // What a new game needs to open, edit and pull: a small placeholder catalog plus its own name and
    // general wording. It wears the current profile's colors and overlay, like an imported collection
    // pack. It starts with rewards off, and going live still checks for command and reward collisions.
    private Dictionary<string, JsonNode> StarterProfileData(string name)
    {
        var profile = new JsonObject
        {
            ["gameName"] = name,
            ["redemptionName"] = "Collect an Item",
            ["itemSingular"] = "item",
            ["itemPlural"] = "items",
            ["commands"] = new JsonObject
            {
                ["inventory"] = "inventory", ["duplicates"] = "duplicates", ["balance"] = "balance"
            }
        };
        if (_store.ReadProfileData(_store.ActiveProfileId, DataKeys.Profile) is { } current)
            foreach (var field in new[] { "theme", "accent", "colors", "designOverrides", "brandKicker", "adminName" })
                if (current[field] is { } value) profile[field] = value.DeepClone();

        var files = new Dictionary<string, JsonNode>(StringComparer.Ordinal)
        {
            [DataKeys.Catalog] = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["collections"] = new JsonObject
                {
                    ["starter_collection"] = new JsonObject
                    {
                        ["displayName"] = "Starter Collection",
                        ["type"] = "permanent",
                        ["weight"] = 100,
                        ["salvageValue"] = 1,
                        ["parts"] = new JsonArray(Enumerable.Range(1, 3).Select(n => (JsonNode)new JsonObject
                        {
                            ["id"] = $"starter_collection_item_{n}", ["name"] = $"Starter Item {n}"
                        }).ToArray())
                    }
                }
            },
            [DataKeys.Boost] = DefaultBoost(),
            [DataKeys.Profile] = NormalizeProfile(profile)
        };
        if (_store.ReadProfileData(_store.ActiveProfileId, DataKeys.OverlayConfig)?.DeepClone() is JsonObject overlay && overlay["appearance"] is JsonObject appearance)
        {
            // Background images are files in the other profile's folder, so they don't come along.
            appearance["backgroundImage"] = "";
            if (JsonUtil.Object(overlay, "stateColors") is { } states)
                foreach (var state in states.Select(pair => pair.Value).OfType<JsonObject>())
                    if (state.ContainsKey("backgroundImage")) state["backgroundImage"] = "";
            files[DataKeys.OverlayConfig] = overlay;
        }
        return files;
    }

    // Older versions created profiles with no game files at all; selecting one left the app unable to
    // load or restart. Fill in only what is missing, and only when nothing suggests there was ever a
    // game here: a catalog that went missing beside viewer data or backups must stay a visible error.
    internal bool RecoverEmptyProfile(string id)
    {
        // "default" comes from the packaged starter data and first-run setup, never from New Profile.
        if (id == "default" || _store.ListProfiles().FirstOrDefault(p => p.Id == id) is not { } info) return false;
        if (HasProfileData(id, DataKeys.Catalog) || HasProfileData(id, DataKeys.Inventory)) return false;
        if (_store.ForProfile(id).ListBackups().Any(b => b.Key is DataKeys.Catalog or DataKeys.Inventory)) return false;

        var missing = StarterProfileData(info.Name)
            .Where(file => !HasProfileData(id, file.Key))
            .ToDictionary(file => file.Key, file => file.Value, StringComparer.Ordinal);
        _store.ImportProfileData(id, missing);
        // An empty profile could be made live without a collision check, as it had nothing to check.
        if (info.IsLive && _store.ReadProfileData(id, DataKeys.Profile) is { } profile
            && LiveProfileCollisions(profile, id).Count > 0) _store.SetProfileActive(id, false);
        return true;
    }

    // A file that exists but cannot be read counts as present, so it is never replaced.
    private bool HasProfileData(string id, string key)
    {
        try { return _store.ReadProfileDataStrict(id, key) is not null; }
        catch { return true; }
    }

    private string GenerateProfileId(string name)
    {
        var existing = _store.ListProfiles().Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var slug = Regex.Replace(name.ToLowerInvariant().Trim(), "[^a-z0-9]+", "-").Trim('-');
        if (string.IsNullOrEmpty(slug)) slug = "profile";
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        var id = slug;
        var counter = 2;
        while (existing.Contains(id)) { id = $"{slug}-{counter++}"; }
        return id;
    }

    // Makes the DISPLAY name unique among existing profiles by appending " (2)", " (3)", … .
    // GenerateProfileId already makes the id unique; this keeps the visible name unambiguous so an
    // import can never produce two identically-labelled profiles (the duplicate-twin footgun).
    private string UniqueProfileName(string name)
    {
        var existing = _store.ListProfiles().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(name)) return name;
        for (var n = 2; n < 1000; n++)
        {
            var suffix = $" ({n})";
            var baseName = name.Length + suffix.Length > 80 ? name[..(80 - suffix.Length)].TrimEnd() : name;
            var candidate = baseName + suffix;
            if (!existing.Contains(candidate)) return candidate;
        }
        return name;
    }

    private bool IsProfileLive(string id) => _store.ListProfiles().Any(p => p.Id == id && p.IsLive);

    private List<string> LiveProfileCollisions(JsonObject profile, string selfProfileId)
    {
        var errors = CommandCollisions(profile, selfProfileId);
        errors.AddRange(RedemptionCollisions(profile, selfProfileId));
        return errors;
    }

    // Returns one error per incoming command word that another LIVE profile already uses, so
    // two simultaneously-active games can't both own (e.g.) !inventory. Excludes selfProfileId.
    private List<string> CommandCollisions(JsonObject profile, string selfProfileId)
    {
        var errors = new List<string>();
        var commands = JsonUtil.Object(profile, "commands");
        if (commands is null) return errors;

        var taken = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // word → owning profile name
        foreach (var other in _store.ListProfiles())
        {
            if (!other.IsLive || other.Id == selfProfileId) continue;
            var otherCommands = _store.ReadProfileData(other.Id, DataKeys.Profile) is { } op ? JsonUtil.Object(op, "commands") : null;
            if (otherCommands is null) continue;
            foreach (var field in CommandFields)
            {
                var word = JsonUtil.String(otherCommands, field);
                if (!string.IsNullOrWhiteSpace(word)) taken[word] = other.Name;
            }
        }
        if (taken.Count == 0) return errors;

        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in CommandFields)
        {
            var word = JsonUtil.String(commands, field);
            if (!string.IsNullOrWhiteSpace(word) && taken.TryGetValue(word, out var owner) && reported.Add(word))
                errors.Add($"Command '!{word}' is already used by the active profile '{owner}'. Rename it before saving.");
        }
        return errors;
    }

    // The native Twitch path maps channel-point reward id -> profile. If two live profiles share
    // the same redemption title, Twitch reward sync can collapse them onto the same reward id.
    private List<string> RedemptionCollisions(JsonObject profile, string selfProfileId)
    {
        var errors = new List<string>();
        var title = JsonUtil.String(profile, "redemptionName").Trim();
        if (string.IsNullOrWhiteSpace(title)) return errors;

        foreach (var other in _store.ListProfiles())
        {
            if (!other.IsLive || other.Id == selfProfileId) continue;
            var otherProfile = _store.ReadProfileData(other.Id, DataKeys.Profile);
            var otherTitle = JsonUtil.String(otherProfile, "redemptionName").Trim();
            if (string.Equals(title, otherTitle, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Redemption '{title}' is already used by the active profile '{other.Name}'. Rename it before saving or going live.");
                break;
            }
        }
        return errors;
    }

    private static JsonObject ProfileObject(ProfileInfo p, JsonObject? twitchRewards = null)
    {
        var profile = new JsonObject
        {
            ["id"] = p.Id,
            ["name"] = p.Name,
            ["createdAt"] = p.CreatedAt.ToString("O"),
            ["isActive"] = p.IsActive,
            ["isLive"] = p.IsLive
        };
        var rewards = JsonUtil.Object(twitchRewards, "rewards");
        if (JsonUtil.Object(rewards, "channelPoints") is { } channelPoints)
        {
            profile["twitchReward"] = JsonUtil.Clone(channelPoints);
        }
        return profile;
    }
}
