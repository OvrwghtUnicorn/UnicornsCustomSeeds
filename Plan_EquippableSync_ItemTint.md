# Plan: Held-item sync and per-mix item colours

Status: **not started**. Written 2026-11-16 as a reference for upcoming work. Part 2 was revised the same day from runtime tint hooks to startup prefab cloning.

## Context

Two problems:

1. **Other players see vanilla items in your hand.** The game syncs a held item only as a `Resources` path string. Every machine `Resources.Load`s that path, so a custom mix always shows the base prefab. This includes weed: `SeedFactory.CloneAvatarEquippablePrefab` builds a coloured vial per mix, but the clone keeps the base `AssetPath`, so it is **never displayed**. Players see the OG Kush vial.
2. **Shared prefabs can't be coloured per mix.** Coca leaf, cocaine base and pseudo clone only their *definition*. Their prefabs (`_Stored`, `_StationItem`, `_Equippable`) are shared with the vanilla item, so they always look vanilla. Patching `Awake`/`Start` doesn't help: it runs on a shared prefab before the game assigns the item, so there's no item ID to read.

Goal: a reusable held-item sync (built here first, later extractable for other mods such as custom guns), plus per-tier and per-mix prefab clones with their own materials, starting with pseudo.

Out of scope for now: cocaine and meth product prefabs (the game already colours them), NPC-held items, migrating weed's other per-mix clones.

---

## Part 1: Held-item sync (`AvatarEquippableSync`)

### How vanilla syncs a held item (decompiled)
1. `Equippable_Viewmodel.Equip(item)` calls `base.Equip(item)` (stores `itemInstance`), then `PlayEquipAnimation()`.
2. `PlayEquipAnimation()` → `Player.Local.SendEquippable_Networked(AvatarEquippable.AssetPath)`, sending a **string only**.
3. Server → `SetEquippable_Networked(assetPath)`, an ObserversRpc that also runs locally.
4. Every machine → `Avatar.SetEquippable(assetPath)` (Avatar.cs:381) → `Resources.Load(path)`, `Instantiate`, `.Equip(avatar)`.

`AvatarEquippable.AssetPath` is a plain `public string` field (AvatarEquippable.cs:179), so it can be reassigned on a runtime clone.

### Design: a tagged path with a vanilla fallback
```
<vanilla resources path>|<namespaced key>      e.g.  …/OGKushSeed_AvatarEquippable|ucs:ogkush_bluehaze_customseed
```
- `|` can't appear in a Resources path, so it's a safe separator.
- The first half is always a real vanilla prefab. A peer without the clone (not built yet, deferred, failed) strips the key and loads the vanilla item. **The worst case is today's behaviour.**
- Keys are namespaced (`ucs:`, later `guns:`) so mods can't collide.

### New file `Managers/AvatarEquippableSync.cs`
```csharp
public static class AvatarEquippableSync
{
    // key -> clone to spawn on receive
    static Dictionary<string, AvatarEquippable> clones;

    // Stamps clone.AssetPath = fallbackPath + "|" + key, then registers it.
    public static void Register(string key, AvatarEquippable clone);
    public static void Unregister(string key);
    public static void Clear(string keyPrefix);   // call on leaving Main, next to the other ClearAll calls
}
```
**Only stamp clones, never base prefabs.** `seedDefinition.Equippable.AvatarEquippable` is the game's own asset; writing to it would tag every vanilla item until the game restarts.

### Patch 1: receiving side, prefix on `Avatar.SetEquippable(string)`
In order:
1. **No-op resend guard:** if `CurrentEquippable != null` and `CurrentEquippable.AssetPath == assetPath` (full tagged string), set `__result = CurrentEquippable` and return false. Needed for the join resync (Patch 2), which re-broadcasts to everyone.
2. If there's no `|`, return true (vanilla, untouched).
3. Split. Set `assetPath = fallback` (via `ref`) so `Resources.Load` never sees the key.
4. If the key is registered: unequip the current item, `Instantiate(clone.gameObject, null)`, `.Equip(__instance)`, set `CurrentEquippable` and `__result`, return false.
5. Otherwise return true. Vanilla loads the fallback.

Applies to players **and** NPCs. NPC callers (NPC.cs:1191/2597) pass vanilla paths, so they're unaffected.

### Patch 2: join resync, host-side postfix on `Player.RpcLogic___SetPlayerLoaded_Server_2166136261`
Vanilla never re-sends what a player is holding to someone who joins later. `Player.OnSpawnServer` resends crouch, name and appearance, but not the equipped item. A joiner calls `SetPlayerLoaded_Server()` once its world is loaded, so it's the right moment:
```csharp
if (!InstanceFinder.IsServer) return;
foreach (Player p in Player.PlayerList)
{
    if (p == null || p == __instance) continue;
    var held = p.Avatar?.CurrentEquippable;
    if (held != null) p.SetEquippable_Networked(held.AssetPath);
}
```
- The host's copy of each avatar already holds the clone, so `held.AssetPath` is the tagged string. No extra state to track.
- This is an ObserversRpc, so everyone receives it. Patch 1's no-op guard prevents an unequip/re-equip flicker for players who already see it.
- **Test** `ProductConsumeAnimation` (sends a path, then empty) to confirm the guard doesn't affect it.

### Sending side
None. A clone's tagged `AssetPath` is sent by vanilla code as-is.

### Weed: the first user
In `SeedFactory.CloneAvatarEquippablePrefab(newDefId)` (and `CocaFactory`'s copy):
```csharp
AvatarEquippableSync.Register("ucs:" + newDefId, newAvatarEquip);
```

### Known limits
| Case | Result |
|---|---|
| A client right after joining, or a `[SEEDWAIT]`-parked seed | Fallback until the next equip (or a resync) |
| A peer without the mod | Logs "Couldn't find equippable", empty hand. The mod is already required on every peer |
| NPC-held custom items | Not covered; same approach later |

### Future extraction (guns etc.)
Only one patch may strip the key, or the second mod's items silently fall back. When a second mod needs this, move this file into a shared library (S1API fork or a small dedicated DLL). The `Register`/`Unregister`/`Clear` API stays the same.

---

## Part 2: Per-item prefab clones with their own materials

**Approach (decided):** clone the prefabs once per tier and once per mix, give the clones **their own materials**, and point the definition at the clones. This is the same pattern `SeedFactory` uses for weed.

Why cloning instead of runtime hooks:
- Nothing shared is touched. `pill red mat` and `round pill pack metal mat` are also used by Paracetamol, Viagra and Addy (16 prefabs share the pack material), and those stay vanilla with **no ID gates and no reset logic**.
- No Harmony patches for colouring. There's no exposure to subclasses that override `Initialize`/`Equip` without calling `base`.
- Cost is small: about 4 prefab copies per tier or mix, plus one material each. A save holds a handful of mixes.

Rejected alternative (for reference): postfix `StoredItem.InitializeStoredItem` / `StationItem.Initialize` / `Equippable.Equip` and tint shared prefabs with `MaterialPropertyBlock`. That needs ID gates, resets and per-class override checks.

### Pseudo facts (confirmed via Unity MCP)
The three tiers share **one** set of prefabs and differ only by definition:

| Asset | ID | `DefaultQuality` |
|---|---|---|
| `Pseudo_LowQuality.asset` | `lowqualitypseudo` | 1 = Poor |
| `Pseudo.asset` | `pseudo` | 2 = Standard |
| `Pseudo_HighQuality.asset` | `highqualitypseudo` | 3 = Premium |

**Correction from in-game testing (2026-11-21):** the live game's materials use **`Universal Render Pipeline/Lit`**, and the rendered colour is **`_BaseColor`**. `_Color` exists but does nothing visible. The pack also has a grey metal texture (`_BaseMap = Round pill pack_Metal_BaseColor`), so the tint multiplies over it. The ripped project's `TestShaderGraph`/`_Color` details below are outdated. `MaterialUtils.CreateTinted` sets both properties.

As read from the ripped project (outdated shader info):

| Target | Material (guid) | Vanilla `_Color` |
|---|---|---|
| Pill | `pill red mat` (`58c2160824b006b408f80c99650b0375`) | ≈ `(0.83, 0.11, 0, 1)` |
| Pack | `round pill pack metal mat` (`c27e75e7cd3fa4a429f36d782af5af1a`) | ≈ `(0.14, 0.79, 0.79, 1)` |

Where they appear:
| Prefab | Renderer(s) | Pill slot | Pack slot |
|---|---|---|---|
| `Pseudo_Stored`, `Pseudo_Equippable`, `Pseudo_AvatarEquippable`, `Pseudo` | `Round pill pack` + `LOD_1` (a multi-material mesh) | one slot of several | one slot of several |
| `Pseudo_StationItem` | `Ingredient/PseudoPill (0–3)/Model/round pill` (4 pills; the pack child is **inactive**) | the only material | — |
| `PseudoPill.prefab` | `PseudoPill/Model/round pill` | the only material | — |

Find slots by `sharedMaterials[i].name` starting with `"pill red mat"` / `"round pill pack metal mat"`. Leave every other slot alone.

### Colours
**Pack = quality tier.** This applies to **vanilla and custom pseudo alike** (decided):
| `EQuality` | Colour | Starting RGB (tune in game) |
|---|---|---|
| Trash (0) | maroon / burgundy | `(0.50, 0.00, 0.13)` |
| Poor (1) | green | `(0.20, 0.70, 0.25)` |
| Standard (2) | blue | `(0.15, 0.40, 0.90)` |
| Premium (3) | magenta | `(0.90, 0.15, 0.75)` |
| Heavenly (4) | gold | `(1.00, 0.78, 0.20)` |

Only Poor, Standard and Premium exist as pseudo items. Trash and Heavenly are mapped for completeness.

**Pill = mix colour, custom pseudo only (decided).** It's a solid colour, from `MethAppearanceSettings.MainColor`, contrast-checked against the pill's **tier pack colour** so it can't disappear into the pack (e.g. a green mix in a green Poor pack):
```csharp
(Color pill, _) = SeedVisualsManager.BoostContrastIfSimilar(mix.MainColor, tierPackColour);
```
Keep only the first result. The pack keeps its exact tier colour. Vanilla pseudo keeps the red pill.

No custom shaders (decided). The pill material is `new Material(pill red mat)` with `_Color` set, so it keeps the game's own lit shader. Gradient pills (via `LabelGradient`, which is unlit, or a new lit Shader Graph) were considered and dropped.

### Build steps
**A. Tier clones (once per session, after the pseudo definitions are in the Registry; `PseudoFactory` init is the natural place):**
For each of the 3 vanilla tier definitions:
1. Clone `StoredItem`, `Equippable` (a plain `Equippable_Viewmodel`), its `AvatarEquippable`, and `StationItem` under a hidden `DontDestroyOnLoad` root (`go.SetActive(false)`, as in `SeedFactory`'s constructor).
2. `new Material(packSource)` → set `_Color` = tier colour. Put it in every pack slot on those clones.
3. Wire up: cloned `Equippable.AvatarEquippable` → the cloned avatar. Register the avatar with `AvatarEquippableSync` as `ucs:<tierId>`.
4. Point the **vanilla** definition at the clones: `def.StoredItem`, `def.Equippable`, `def.StationItem`. This is a runtime-only change to a session-lived ScriptableObject. Every peer does the same, and saves store IDs, not prefabs. Guard it so it runs only once per session, and don't stack clones on a second load.

**B. Mix clones (per custom pseudo, in `PseudoFactory` where it clones the definition):**
1. Clone from **its tier's clones** (so the pack colour carries over), not from the vanilla prefabs.
2. `new Material(pillSource)` → `_Color` = the contrast-checked mix colour (see Colours). Put it in every pill slot (the pack's pill slot plus the 4 `round pill` renderers in the station item).
3. Register the avatar clone as `ucs:<customPseudoId>`.
4. Replace `clone.StationItem = basePseudoDefinition.StationItem` (PseudoFactory.cs:265) and the matching `StoredItem`/`Equippable` lines with the mix's clones.

**Material helper** (one small static method, reused by both steps):
```csharp
static void ReplaceSlot(GameObject root, string sourceMatPrefix, Material replacement)
{
    foreach (var r in root.GetComponentsInChildren<Renderer>(true))
    {
        var mats = r.sharedMaterials;                // a copy; edits don't apply until assigned back
        bool changed = false;
        for (int i = 0; i < mats.Length; i++)
            if (mats[i] != null && mats[i].name.StartsWith(sourceMatPrefix)) { mats[i] = replacement; changed = true; }
        if (changed) r.sharedMaterials = mats;       // must assign the whole array back
    }
}
```
Run it **only on clones**. The renderer's `sharedMaterials` on a clone is that clone's own array, so the vanilla prefab is untouched. Create one `Material` per tier and one per mix, then share it across that item's clones. Destroy the mix materials in the manager's `ClearAll`.

### To verify while building
1. **Spawns that bypass the definition:** what uses `Pseudo.prefab` (the bare model) and `PseudoPill.prefab` directly? Anything that loads by `Resources` path still shows vanilla. Find those callers in the decompiled code.
2. **Chemistry station:** does it instantiate `def.StationItem` (picks up the clone) or keep its own reference?
3. **The pack prefabs' third material** (guid `5831b5a1f12ec2540b4782f16c938f05`): unknown purpose. Leave it alone unless it turns out to be the visible pack plastic.

### Later targets: same approach
- **Coca leaf:** `CocaLeaf/Coca Leaf/Coca leaf/Leaf` and `Stem`. `CocaFactory` already clones the leaf definition (`clone.StationItem = baseCocaLeafDefinition.StationItem`, line 321).
- **Cocaine base:** `Cocaine Base/cocaine base/CocaineBase_LOD0–3`. `CocaFactory` already clones its station item (line 282), so extend it with a material swap.
- **Still to check:** coca `_Stored`/`_Equippable`/`_AvatarEquippable` hierarchies, and whether the cauldron and drying rack draw their own leaf meshes.
- **Plants:** `CocaFactory.ClonePlantPrefab` already clones per mix. No change.

---

## Implementation order
1. `AvatarEquippableSync` + Patch 1 + weed registration. **Test:** equip a custom seed; your third-person vial and a second player's view are coloured.
2. Patch 2 (join resync). **Test:** hold a custom seed and have someone join; they see it without you re-equipping. No flicker for players already in the game.
3. **Pseudo tier clones (step A).** **Test:** buy low/standard/high pseudo; packs are green/blue/magenta in hand, on shelves and in third person. Paracetamol and Viagra packs stay vanilla.
4. **Pseudo mix clones (step B).** **Test:** a custom pseudo shows the mix-coloured pill in its tier's pack, and on the chemistry station all 4 pills are the mix colour.
5. Coca leaf and cocaine base, the same way.

## Files
- **New:** `Managers/AvatarEquippableSync.cs`, `Patches/AvatarEquippablePatches.cs`, and a small material helper (e.g. `TemplateUtils/MaterialUtils.cs`)
- **Edit:**
  - `Seeds/SeedFactory.cs`, `Seeds/CocaFactory.cs` (register avatar clones)
  - `Seeds/PseudoFactory.cs` (tier clones and mix clones; replace the shared prefab references)
  - `Seeds/CocaFactory.cs` (later: leaf and base material swaps)
  - each manager's `ClearAll` (clear the sync keys, destroy mix materials)
- Mirror `#if IL2CPP` / `#elif MONO` in every new file. `RpcLogic___SetPlayerLoaded_Server_2166136261` and `SetEquippable_Networked` are private; patch them by string name.

## Verification
1. `dotnet build UnicornsCustomSeeds.csproj -c IL2CPP` and `-c MONO`.
2. Single player: steps 1, 3 and 4 above.
3. Two clients: steps 1 and 2, plus one equip on the client before its `[NET-JSON]` rebuild finishes (expect the fallback, not an error).
4. Vanilla regression: Paracetamol, Viagra and Addy look unchanged; vanilla seeds and a gun equip normally; consuming a product works.
5. Changelog: note that vanilla pseudo packs are now colour-coded by quality.
