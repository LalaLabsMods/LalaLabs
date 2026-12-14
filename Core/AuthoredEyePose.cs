using System.Numerics;

namespace LalaTrainer.Core;

internal sealed record AuthoredEyePose(string Key,string Name,string Tags,string Primary,float Strength=1,
    string? Secondary=null,float Blend=0,float Yaw=0,float Pitch=0,float Divergence=0,
    float BrowLift=0,float InnerBrowLift=0,float BrowAsymmetry=0)
{
    internal static AuthoredEyePose? Find(string key)=>All.FirstOrDefault(p=>p.Key==key);
    internal static readonly AuthoredEyePose[] All=
    [
        new("trial_eyes_rolled_back","Rolled Back Eyes","Custom|Rolled eyes|Looking up|Open eyes","surprised",.3f,Pitch:38,BrowLift:.0005f),
        new("trial_eyes_dazed","Dazed Stare","Custom|Dazed|Tired","sleep",.32f,Secondary:"surprised",Blend:.2f,Pitch:13,Divergence:7,InnerBrowLift:.0006f),
        new("trial_eyes_glance_left","Glance Left","Custom|Looking left|Open eyes","happysmile",.12f,Yaw:23),
        new("trial_eyes_glance_right","Glance Right","Custom|Looking right|Open eyes","happysmile",.12f,Yaw:-23),
        new("trial_eyes_half_lids","Sleepy Half-Lids","Custom|Tired|Squint|Looking down","sleep",.6f,Pitch:-7,BrowLift:-.0004f),
        new("trial_eyes_suspicious","Suspicious Squint","Custom|Suspicious|Squint|Looking left","wicked_grin",.65f,Yaw:12,InnerBrowLift:-.001f),
        new("trial_eyes_one_brow","One Brow Raised","Custom|Thoughtful|Raised brows","think",.2f,BrowLift:.0015f,InnerBrowLift:.0004f,BrowAsymmetry:1),
        new("trial_eyes_alarm","Wide-Eyed Alarm","Custom|Surprised|Open eyes|Raised brows","surprised",.85f,Secondary:"freeze",Blend:.2f,BrowLift:.001f),
        new("trial_eyes_crossed","Cross-Eyed","Custom|Playful|Crossed eyes|Open eyes","surprised",.22f,Divergence:-13,Pitch:2),
        new("trial_eyes_wink","Playful Side Wink","Custom|Playful|Wink|Looking right","wink",.85f,Secondary:"grin",Blend:.12f,Yaw:-12,BrowLift:.0006f,BrowAsymmetry:-.7f),
    ];
}

public static partial class PapInspector
{
    private static bool IsStudioEyeBone(string name)=>name.Contains("eye",StringComparison.Ordinal)
        ||name.Contains("mab",StringComparison.Ordinal)||name.Contains("mayu",StringComparison.Ordinal)
        ||name.Contains("miken",StringComparison.Ordinal)||name.Contains("memoto",StringComparison.Ordinal);

    internal static byte[] AuthorEyePose(byte[] template,byte[] first,byte[]? second,
        YasMotionTransfer.FaceRig rig,AuthoredEyePose profile,CancellationToken token)
    {
        var a=ReadAuthoredStatic(first,rig,token);var b=second is null?a:ReadAuthoredStatic(second,rig,token);
        var poses=rig.Names.Select(_=>AuthoredIdentity()).ToArray();
        foreach(var bone in Enumerable.Range(0,rig.Names.Length))
        {
            token.ThrowIfCancellationRequested();var name=rig.Names[bone];
            if(!IsStudioEyeBone(name)||name.StartsWith("j_f_noanim_",StringComparison.Ordinal))continue;
            var t=Vector3.Lerp(AuthoredTranslation(a[bone]),AuthoredTranslation(b[bone]),profile.Blend)*profile.Strength;
            var q=Quaternion.Slerp(Quaternion.Identity,Quaternion.Slerp(AuthoredRotation(a[bone]),AuthoredRotation(b[bone]),profile.Blend),profile.Strength);
            var s=Vector3.Lerp(Vector3.One,Vector3.Lerp(AuthoredScale(a[bone]),AuthoredScale(b[bone]),profile.Blend),profile.Strength);
            poses[bone]=AuthoredValues(t,q,s);
        }
        foreach(var (side,sign) in new[]{("l",1f),("r",-1f)})
        {
            var eye=Array.IndexOf(rig.Names,"j_f_eye_"+side);var parameter=Array.IndexOf(rig.Names,"j_f_eyeprm_02_"+side);
            if(eye<0||parameter<0)throw new InvalidDataException("The trial eye pose is missing a required gaze control.");
            var yaw=(profile.Yaw+sign*profile.Divergence)*MathF.PI/180;var pitch=profile.Pitch*MathF.PI/180;
            var gaze=Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY,yaw)*Quaternion.CreateFromAxisAngle(Vector3.UnitZ,pitch));
            // Native gaze uses the eyeball rotation plus a compensating translation
            // around its resting centre. Without compensation the eyeball moves out of its socket.
            var pivot=AuthoredTranslation(rig.Rest[eye]);
            var q=Quaternion.Normalize(gaze*AuthoredRotation(poses[eye]));
            // Recompute after blending too: scaling a native gaze's translation
            // and rotation independently would otherwise shift its eye centre.
            var t=pivot-Vector3.Transform(pivot,q);
            poses[eye]=AuthoredValues(t,q,AuthoredScale(poses[eye]));
            poses[parameter]=AuthoredValues(AuthoredTranslation(poses[parameter]),
                Quaternion.Normalize(gaze*AuthoredRotation(poses[parameter])),AuthoredScale(poses[parameter]));
            var weight=1+sign*profile.BrowAsymmetry;
            foreach(var stem in new[]{"j_f_mayu_","j_f_mmayu_","j_f_miken_01_"})
            {
                var bone=Array.IndexOf(rig.Names,stem+side);if(bone<0)continue;
                // Primary brow controls own their child chains; do not move both generations.
                poses[bone][1]+=(profile.BrowLift+(stem=="j_f_miken_01_"?profile.InnerBrowLift:0))*weight;
            }
        }
        foreach(var pose in poses)
        {
            var scale=AuthoredScale(pose);
            if(pose.Any(v=>!float.IsFinite(v))||AuthoredTranslation(pose).Length()>.08f
                ||scale.X is <.4f or >1.8f||scale.Y is <.4f or >1.8f||scale.Z is <.4f or >1.8f)
                throw new InvalidDataException("The trial eye pose exceeds its facial bounds.");
        }
        return WriteAuthoredStatic(template,rig,poses,token);
    }
}
