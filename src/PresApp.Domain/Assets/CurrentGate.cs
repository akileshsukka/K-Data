namespace PresApp.Domain.Assets;

/// <summary>Current Gate of a preserved asset. Stored as text (New, G1..G10, RemovedFromSite; G9 and G10 only for instruments of Form Y3, see <see cref="GateSteps"/>).</summary>
public enum CurrentGate
{
    New = 0,
    G1 = 1,
    G2 = 2,
    G3 = 3,
    G4 = 4,
    G5 = 5,
    G6 = 6,
    G7 = 7,
    G8 = 8,
    G9 = 9,
    G10 = 10,
    RemovedFromSite = 99
}
