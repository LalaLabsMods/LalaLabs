using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private (object?[] Poses, int[] Bones) SampleBoneFilter(byte[] bytes, DiagnosticPap info, byte[] skeleton, bool face, CancellationToken token)
    {
        if (!face && PapInspector.IsCompactBodyEditing(info))
        {
            var compact = PapInspector.PrepareCompactBodyEditing(bytes, token);
            var compactRig = PapInspector.ReadPrimaryBodyRig(skeleton);
            _ = PapInspector.EditingFrameCount(bytes, info, compactRig, false, token);
            var compactInfo = PapInspector.InspectDiagnostic(compact.Source, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
            var motion = SamplePersistentRig(compact.Source, compactInfo, skeleton, compact.Frames, compactRig, token, editing: true);
            return (motion.Poses, motion.Bones);
        }
        var rig = PapInspector.ReadEditingRig(skeleton, info.Motions.Single().Binding, info.DeclaredModel);
        var frames = PapInspector.EditingFrameCount(bytes, info, rig, face, token);
        var sampled = SamplePersistentRig(bytes, info, skeleton, frames, rig, token, editing: true);
        return (sampled.Poses, sampled.Bones);
    }
}
