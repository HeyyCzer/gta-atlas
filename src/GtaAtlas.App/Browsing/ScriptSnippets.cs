using System.Text.Json;
using GtaAtlas.Data;

namespace GtaAtlas.App.Browsing;

/// <summary>Ready-to-paste FiveM Lua that spawns, wears, plays or loads an asset.</summary>
public static class ScriptSnippets
{
    /// <param name="texture">Clothing texture to apply.</param>
    /// <returns>Null when scripts have no direct way to use the asset (e.g. an MLO without coordinates).</returns>
    public static string? Lua(AssetSummary a, string? data = null, int texture = 0) => a.Kind switch
    {
        AssetKind.Prop => Spawn(a, "CreateObject(model, coords.x, coords.y, coords.z, true, true, false)", "object"),
        AssetKind.Vehicle => Spawn(a, "CreateVehicle(model, coords.x, coords.y, coords.z, GetEntityHeading(PlayerPedId()), true, false)", "vehicle"),
        AssetKind.Ped => Spawn(a, "CreatePed(4, model, coords.x, coords.y, coords.z, GetEntityHeading(PlayerPedId()), true, false)", "ped"),
        AssetKind.Clothing => Clothing(data, texture),
        AssetKind.AnimDict => LoadDict(a.Name),
        AssetKind.Anim when AssetText.AnimDictOf(a) is { } dict =>
            LoadDict(dict) + $"\nTaskPlayAnim(PlayerPedId(), dict, {Quote(a.Name)}, 8.0, -8.0, -1, 1, 0.0, false, false, false)",
        AssetKind.Ymap => $"RequestIpl({Quote(a.Name)})",
        _ => null,
    };

    private static string Spawn(AssetSummary a, string create, string variable) =>
        $"""
        local model = {Model(a)}
        RequestModel(model)
        while not HasModelLoaded(model) do Wait(0) end
        local coords = GetEntityCoords(PlayerPedId())
        local {variable} = {create}
        SetModelAsNoLongerNeeded(model)
        """.ReplaceLineEndings("\n");

    private static string LoadDict(string dict) =>
        $"""
        local dict = {Quote(dict)}
        RequestAnimDict(dict)
        while not HasAnimDictLoaded(dict) do Wait(0) end
        """.ReplaceLineEndings("\n");

    private static string? Clothing(string? data, int texture)
    {
        if (string.IsNullOrEmpty(data))
            return null;
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        if (!root.TryGetProperty("slot", out var slot) || !root.TryGetProperty("drawable", out var drawable))
            return null;
        return root.TryGetProperty("prop", out var prop) && prop.GetBoolean()
            ? $"SetPedPropIndex(PlayerPedId(), {slot.GetInt32()}, {drawable.GetInt32()}, {texture}, true)"
            : $"SetPedComponentVariation(PlayerPedId(), {slot.GetInt32()}, {drawable.GetInt32()}, {texture}, 0)";
    }

    /// <summary>A compile-time hash literal, or the number itself when only the hash is known.</summary>
    private static string Model(AssetSummary a) => a.Name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? HashText.ToHex(a.Hash) : $"`{a.Name}`";

    private static string Quote(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
}
