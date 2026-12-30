using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Needs;

/// <summary>Everything the colony has to notice and react to.</summary>
public enum ColonyNeed
{
    HungryBrood, ColonyShortOfFood, FoodSourceFound, NestTooSmall, DiggingUnderway, Threat, BroodClimateWrong, QueenLocation, WasteBuildUp, Thirst, WaterFound,
    DirtyNestmates, NeglectedBrood,
}

/// <summary>
/// What an ant's network can be told, as far as a need depends on it. The ant's own state (hunger, age, load, current
/// activity) is added in the sensing step.
/// </summary>
public enum AntInput
{
    FoodTrailLevel, FoodTrailGradient, DiggingLevel, DiggingGradient, AlarmLevel, AlarmGradient, BroodQueenLevel, BroodQueenGradient,
    WasteLevel, WasteGradient, Temperature, Humidity, Light, Crowding, FoodNearby, HostileScentNearby, HungryBroodNearby, HungrierNestmateNearby, StoresNearby,
    ThirstNearby, WaterNearby, WaterTrailLevel, WaterTrailGradient,
    DustyNestmateNearby, NeglectedBroodNearby,
}

public enum NeedStatus { Idea, Implemented, Tested }

/// <param name="Cue">What gives the need away, in words.</param>
/// <param name="SensedBy">Which ants are in a position to notice.</param>
/// <param name="Fields">The fields that carry the cue; none when ants notice it on each other or on the brood.</param>
/// <param name="Inputs">The network inputs that carry it. Without one, no network can ever learn to respond.</param>
public sealed record NeedEntry(ColonyNeed Need, string Cue, string SensedBy, FieldId[] Fields, AntInput[] Inputs, NeedStatus Status);

/// <summary>
/// The rule behind the whole colony: nobody tells the ants what matters. Every need gives off a cue that some ant can
/// sense where it is. This list keeps that true, and a test fails when a need is missing from it or has no input.
/// </summary>
public static class ColonyNeeds
{
    public static readonly IReadOnlyList<NeedEntry> All = new NeedEntry[]
    {
        new(ColonyNeed.HungryBrood, "larvae smell hungrier the longer they wait", "ants in brood chambers",
            new FieldId[0], new[] { AntInput.HungryBroodNearby }, NeedStatus.Implemented),
        new(ColonyNeed.ColonyShortOfFood, "little in the stores around it, and nestmates hungrier than itself", "ants in the nest",
            new FieldId[0], new[] { AntInput.StoresNearby, AntInput.HungrierNestmateNearby }, NeedStatus.Tested),
        new(ColonyNeed.FoodSourceFound, "the smell of the food, and a trail, stronger the more is left", "anyone near it or crossing the trail",
            new[] { FieldId.FoodTrail }, new[] { AntInput.FoodTrailLevel, AntInput.FoodTrailGradient, AntInput.FoodNearby }, NeedStatus.Tested),
        new(ColonyNeed.NestTooSmall, "crowding", "ants in packed chambers",
            new FieldId[0], new[] { AntInput.Crowding }, NeedStatus.Implemented),
        new(ColonyNeed.DiggingUnderway, "digging scent at the tunnel face", "ants near it",
            new[] { FieldId.Digging }, new[] { AntInput.DiggingLevel, AntInput.DiggingGradient }, NeedStatus.Implemented),
        new(ColonyNeed.Threat, "alarm scent, and a hostile scent on the intruder", "ants in range",
            new[] { FieldId.Alarm }, new[] { AntInput.AlarmLevel, AntInput.AlarmGradient, AntInput.HostileScentNearby }, NeedStatus.Idea),
        new(ColonyNeed.BroodClimateWrong, "temperature, damp and light around the brood", "brood tenders",
            new[] { FieldId.Temperature, FieldId.Humidity }, new[] { AntInput.Temperature, AntInput.Humidity, AntInput.Light }, NeedStatus.Implemented),
        new(ColonyNeed.QueenLocation, "the queen's scent", "ants nearby",
            new[] { FieldId.BroodQueen }, new[] { AntInput.BroodQueenLevel, AntInput.BroodQueenGradient }, NeedStatus.Tested),
        new(ColonyNeed.WasteBuildUp, "waste smells", "ants nearby",
            new[] { FieldId.Waste }, new[] { AntInput.WasteLevel, AntInput.WasteGradient }, NeedStatus.Tested),
        new(ColonyNeed.Thirst, "its own dryness, and nestmates, larvae or the queen that would take a sip", "everybody, and ants in the nest",
            new FieldId[0], new[] { AntInput.ThirstNearby }, NeedStatus.Tested),
        new(ColonyNeed.WaterFound, "the smell of water, and a trail that lasts", "anyone near it or crossing the trail",
            new[] { FieldId.WaterTrail }, new[] { AntInput.WaterNearby, AntInput.WaterTrailLevel, AntInput.WaterTrailGradient }, NeedStatus.Tested),
        new(ColonyNeed.DirtyNestmates, "dust on itself and on others", "resting ants near them",
            new FieldId[0], new[] { AntInput.DustyNestmateNearby }, NeedStatus.Tested),
        new(ColonyNeed.NeglectedBrood, "brood that nobody has licked and turned for a while", "ants in brood chambers",
            new FieldId[0], new[] { AntInput.NeglectedBroodNearby }, NeedStatus.Tested),
    };

    /// <summary>What is wrong with a list of needs; empty when every need can be noticed.</summary>
    public static List<string> Check(IReadOnlyList<NeedEntry> entries)
    {
        var problems = new List<string>();
        foreach (var need in Enum.GetValues<ColonyNeed>())
        {
            int n = entries.Count(e => e.Need == need);
            if (n != 1) problems.Add($"{need}: listed {n} times");
        }
        foreach (var e in entries)
        {
            if (string.IsNullOrWhiteSpace(e.Cue)) problems.Add($"{e.Need}: no cue");
            if (string.IsNullOrWhiteSpace(e.SensedBy)) problems.Add($"{e.Need}: nobody senses it");
            if (e.Inputs.Length == 0) problems.Add($"{e.Need}: the cue reaches no network input");
        }
        foreach (var i in Enum.GetValues<AntInput>())
            if (!entries.Any(e => e.Inputs.Contains(i))) problems.Add($"{i}: an input no need uses");
        return problems;
    }
}
