using System.Text.Json.Nodes;

namespace Coh3Builds.GameData.Builds;

/// <summary>
/// Choice steps: a build step that depends on what the opponent does ("at 1:30, if they open with a
/// machine gun, a Dingo; otherwise a third Infantry Section"). Each option has a condition from a fixed
/// vocabulary (<see cref="Signals"/>), so the report and the spoken alarm can say it in either
/// language without the model's free text, and optionally the opponent faction it applies to, which
/// the alarm settles by itself once it knows who you are playing. The alarm cannot see the game, so a
/// condition that is not a faction is said aloud for the player to decide.
/// </summary>
public static class BuildChoices
{
    public const string ChoiceKind = "choice";

    /// <summary>The option to take when no other condition holds.</summary>
    public const string Otherwise = "otherwise";

    public static bool IsChoice(JsonNode? step) => step?["kind"]?.GetValue<string>() == ChoiceKind;

    /// <summary>What an option reacts to, in English and Portuguese, said before the option ("if you see light vehicles, ...").</summary>
    public static readonly IReadOnlyDictionary<string, (string English, string Portuguese)> Signals = new Dictionary<string, (string, string)>
    {
        ["lightVehicles"] = ("if you see light vehicles", "se vir veículos leves"),
        ["armor"] = ("if you see tanks", "se vir tanques"),
        ["earlyMachineGun"] = ("if they open with a machine gun", "se abrir com metralhadora"),
        ["machineGunHolds"] = ("if a machine gun locks the center", "se a metralhadora travar o centro"),
        ["infantry"] = ("if they go mostly infantry", "se vier só infantaria"),
        ["entrenched"] = ("if they dig in", "se estiver entrincheirado"),
        ["aggressive"] = ("if they rush you", "se vier agressivo"),
        ["artillery"] = ("if they use artillery or mortars", "se usar artilharia ou morteiro"),
        ["openMap"] = ("if the map is open", "se o mapa estiver aberto"),
        [Otherwise] = ("otherwise", "senão"),
    };

    public static string FactionName(string faction, bool portuguese) => faction switch
    {
        "AfrikaKorps" => "DAK",
        "Americans" => portuguese ? "americanos" : "Americans",
        "British" => portuguese ? "britânicos" : "British",
        _ => faction,
    };

    /// <summary>"against DAK, if you see light vehicles" — the faction part only when the option has one.</summary>
    public static string Condition(string? signal, string? vsFaction, bool portuguese)
    {
        var parts = new List<string>();
        if (vsFaction is not null)
            parts.Add($"{(portuguese ? "contra" : "against")} {FactionName(vsFaction, portuguese)}");
        if (signal is not null && Signals.TryGetValue(signal, out var text) && (signal != Otherwise || parts.Count == 0))
            parts.Add(portuguese ? text.Portuguese : text.English);
        return string.Join(", ", parts);
    }

    public static string? Signal(JsonNode? option) => option?["if"]?.GetValue<string>();

    public static string? VsFaction(JsonNode? option) => option?["vsFaction"]?.GetValue<string>();
}
