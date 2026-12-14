using System.Buffers.Binary;
using LalaTrainer.Core;

namespace LalaLabs;

// Inspect selected assets once on the preparation worker, never during clock polling.
internal static class PlaybackPositionTargets
{
    internal static PlaybackPosition.Target[] Read(IReadOnlyDictionary<string,string> expected)
    {
        var body=expected.Where(p=>p.Key.Contains("/animation/a",StringComparison.OrdinalIgnoreCase)).ToArray();
        var paths=body.Length>0?body:expected.Where(p=>p.Key.Contains("/animation/f",StringComparison.OrdinalIgnoreCase)).ToArray();
        var result=new List<PlaybackPosition.Target>();var inspected=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        Span<byte> header=stackalloc byte[26];
        foreach(var pair in paths)
        {
            if(!inspected.TryGetValue(pair.Value,out var binding))
            {
                binding=-1;
                try
                {
                    using var input=File.OpenRead(pair.Value);input.ReadExactly(header);
                    if(header[..4].SequenceEqual("pap "u8))
                    {
                        var count=BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
                        if(count==1)binding=0;
                        else if(count==2&&body.Length>0&&input.Length<=PapInspector.AnimationEditByteLimit)
                            binding=PapInspector.ManualLipBodyClipIndex(File.ReadAllBytes(pair.Value));
                    }
                }
                catch(Exception ex)when(ex is IOException or ArgumentException or UnauthorizedAccessException or UserNoticeException){ }
                inspected[pair.Value]=binding;
            }
            result.Add(new(pair.Key,binding));result.Add(new(pair.Value,binding));
        }
        return result.Distinct().ToArray();
    }
}
