namespace DayLink.Windows;

// GA4 Measurement Protocol API secret for the DayLink property.
// The committed value is empty on purpose: the ping stays inert.
// The release build fills this in from
// ~/workspace/daylink-1.1/ga/mp-secret.txt (provisioned by the
// website team in GA Admin) and restores the empty stub afterward,
// so the secret never lands in the repo.
internal static class GaSecret
{
    public const string Value = "";
}
