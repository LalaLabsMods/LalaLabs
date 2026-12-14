using System.Text.RegularExpressions;

namespace LalaTrainer.Core;

internal sealed partial class AutomaticConversion
{
    // Explicitly requested diagnostic experiment, not an IVCS-wide block or a
    // skeleton-repair heuristic. Scope to option 308's recognised body route.
    private static bool Option308FaceTest(TestOption option,Redirect redirect)
        => Regex.IsMatch(option.Label,@"(?:^| / )308(?=\s|\[|$)",RegexOptions.CultureInvariant)
            && redirect.Key.Contains("/animation/a",StringComparison.Ordinal)
            && redirect.Asset.Source.Repair is Repair.RetargetNofflebones or Repair.RetargetNofflebonesPredictive;
private Redirect SuppressOption308Faces(TestOption option,Redirect redirect)
{ return redirect; }}
