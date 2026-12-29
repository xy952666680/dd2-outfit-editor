using System.Numerics;
using ReeLib;
using ReeLib.Common;
using ReeLib.Mot;
using ReeLib.Motlist;

namespace DD2OutfitEditor.Core;

public sealed record MotKeyJson(float t, float[] v);

public sealed record MotTrackJson(
    string bone, string kind, int keyCount, uint frameRate, MotKeyJson[] keys);

public sealed record MotMotionJson(
    int index, string name, uint hash, float duration, int boneCount);

/// <summary>motlist 的列表形状；motion 省略时返回这个，不输出关键帧。</summary>
public sealed record MotListJson(
    string name, string kind, MotMotionJson[] motions, string? error = null);

/// <summary>单条 clip。T/R/S 分轨，t 单位秒；没有轨道的骨不输出。</summary>
public sealed record MotClipJson(
    string name, string kind, float duration, uint frameRate,
    int boneHits, int boneMisses, MotTrackJson[] tracks, string? error = null);

/// <summary>
/// .mot / .motlist 只读解析。C# 只负责把 REE-Lib 的压缩轨展开成扁平关键帧，
/// 不做插值、不碰渲染。motlist 必须先列 motions，再由 motion 下标取单条 clip。
/// </summary>
public static class MotReader
{
    public static MotListJson ReadMotlist(string name, byte[] bytes, string path)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), path);
        var file = new MotlistFile(fh);
        file.Read();

        var motions = file.Motions.Select((motion, index) =>
        {
            var mot = motion.MotFile as MotFile;
            var motionName = motion.MotFile?.Name ?? "motion_" + index;
            var duration = mot != null ? DurationOf(mot) : 0f;
            var hash = motion.tagHash != 0
                ? motion.tagHash
                : MurMur3HashUtils.GetHash(motionName);
            return new MotMotionJson(index, motionName, hash, duration, mot?.Bones.Count ?? 0);
        }).ToArray();
        return new MotListJson(name, "motlist", motions);
    }

    public static MotClipJson ReadMotlistClip(string name, byte[] bytes, string path, int motionIndex)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), path);
        var file = new MotlistFile(fh);
        file.Read();
        if (motionIndex < 0 || motionIndex >= file.Motions.Count)
            return new MotClipJson(name, "motlist", 0, 0, 0, 0, [], "motion_out_of_range");
        var motion = file.Motions[motionIndex];
        if (motion.MotFile is not MotFile mot)
            return new MotClipJson(name, "motlist", 0, 0, 0, 0, [], "motion_not_embedded");
        return BuildClip(mot, motion.MotFile?.Name ?? name, "motlist");
    }

    public static MotClipJson ReadMot(string name, byte[] bytes, string path)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), path);
        var file = new MotFile(fh);
        file.Read();
        return BuildClip(file, file.Name ?? name, "mot");
    }

    private static MotClipJson BuildClip(MotFile mot, string name, string kind)
    {
        var headerRate = (uint)mot.Header.FrameRate;
        if (headerRate == 0) headerRate = 30;
        var tracks = new List<MotTrackJson>();
        var misses = 0;

        foreach (var clip in mot.BoneClips)
        {
            var bone = clip.ClipHeader.boneName;
            if (string.IsNullOrWhiteSpace(bone))
                bone = mot.GetBoneByHash(clip.ClipHeader.boneHash)?.boneName;
            if (string.IsNullOrWhiteSpace(bone))
            {
                misses++;
                continue;
            }

            AddTrack(tracks, bone, "t", clip.Translation, headerRate);
            AddTrack(tracks, bone, "r", clip.Rotation, headerRate);
            AddTrack(tracks, bone, "s", clip.Scale, headerRate);
        }

        var duration = DurationOf(mot);
        if (duration <= 0 && tracks.Count > 0)
            duration = tracks.SelectMany(t => t.keys).Select(k => k.t).DefaultIfEmpty(0).Max();
        return new MotClipJson(name, kind, duration, headerRate, tracks.Count(t => t.keys.Length > 0), misses, tracks.ToArray());
    }

    private static void AddTrack(List<MotTrackJson> output, string bone, string kind, Track? track, uint headerRate)
    {
        if (track == null || track.keyCount <= 0) return;
        var values = kind switch
        {
            "t" => track.translations?.Select(v => new[] { v.X, v.Y, v.Z }).ToArray(),
            // 实测游戏 4.2.0.0 样本（ch00_000_eve58 等）：scale 轨 TrackType=Vector3、值在 translations（不是 floats）；MotReader 输出 14 条 s 轨
            "s" => track.translations?.Select(v => new[] { v.X, v.Y, v.Z }).ToArray(),
            "r" => track.rotations?.Select(q => new[] { q.X, q.Y, q.Z, q.W }).ToArray(),
            _ => null,
        };
        if (values == null || values.Length == 0) return;

        var count = Math.Min(track.keyCount, values.Length);
        var frameRate = track.frameRate != 0 ? track.frameRate : headerRate;
        if (frameRate == 0) frameRate = 30;
        var keys = new MotKeyJson[count];
        // REE-Lib 实测 DD2 样本的 frameIndexes 已是绝对帧（0..300）；
        // 如果某个文件真的存 delta（末值远小于 maxFrame），再逐项累加。
        var frames = track.frameIndexes;
        var absolute = frames == null || track.maxFrame <= 0 || frames[^1] >= track.maxFrame * 0.8f;
        var frame = 0;
        for (var i = 0; i < count; i++)
        {
            var raw = frames != null && i < frames.Length ? frames[i] : 0;
            frame = absolute ? raw : frame + raw;
            keys[i] = new MotKeyJson(frame / (float)frameRate, values[i]);
        }
        output.Add(new MotTrackJson(bone, kind, count, frameRate, keys));
    }

    private static float DurationOf(MotFile mot)
    {
        var rate = mot.Header.FrameRate != 0 ? mot.Header.FrameRate : 30;
        if (mot.Header.endFrame > 0) return mot.Header.endFrame / (float)rate;
        if (mot.Header.frameCount > 0) return mot.Header.frameCount / (float)rate;
        return 0;
    }

    /// <summary>
    /// 这条 clip 的骨名有多少在目标骨架里：绑不上的就是怪物/道具动作集的特征。
    /// 用 rest 表的键当目标骨架（body_000_* 的 T-pose 骨名表）。
    /// </summary>
    public static (int Hit, int Total, string[] Missing) Coverage(
        MotClipJson clip, IReadOnlyDictionary<string, float[]> skeleton)
    {
        var bones = clip.tracks.Select(t => t.bone).Distinct(StringComparer.Ordinal).ToArray();
        var missing = bones.Where(b => !skeleton.ContainsKey(b)).OrderBy(b => b, StringComparer.Ordinal).ToArray();
        return (bones.Length - missing.Length, bones.Length, missing);
    }

    /// <summary>手指骨：`L_Hand_MiddleF_1` / `R_Hand_ThumbF_0` 这类，不算「身体在动」。</summary>
    private static readonly System.Text.RegularExpressions.Regex FingerBone =
        new(@"_Hand_\w*F_\d+$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>四肢：上臂/前臂/手（含锁骨）与大腿/小腿/脚。躯干/头/髋的微动不算「看得出来的动作」。</summary>
    private static readonly System.Text.RegularExpressions.Regex LimbBone =
        new(@"^[LR]_(Arm|Leg)_", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// 每条 motion 的「四肢最大偏离 T-pose 角度」（度）。
    /// 口径：只比较四肢骨（`^[LR]_(Arm|Leg)_`，排除手指）的旋转与其 T-pose 旋转的夹角；
    /// 动作里没有四肢轨 = 四肢停在 T-pose → 0。这种姿势游戏里不会单独播，说明是局部叠加层。
    /// 一趟解析全部 motion，不要逐条 ReadMotlistClip（那是 N 次全量解析）。
    /// </summary>
    public static Dictionary<int, double> ReadMotlistRestDeviation(
        string name, byte[] bytes, string path, IReadOnlyDictionary<string, float[]> rest)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), path);
        var file = new MotlistFile(fh);
        file.Read();

        var result = new Dictionary<int, double>();
        for (var i = 0; i < file.Motions.Count; i++)
        {
            var motion = file.Motions[i];
            if (motion.MotFile is not MotFile mot) continue;
            var motionName = mot.Name ?? motion.MotFile?.Name ?? ("motion_" + i);
            var clip = BuildClip(mot, motionName, "motlist");

            var max = 0.0;
            foreach (var track in clip.tracks)
            {
                if (track.kind != "r") continue;
                if (!LimbBone.IsMatch(track.bone) || FingerBone.IsMatch(track.bone)) continue;
                if (!rest.TryGetValue(track.bone, out var restQ)) continue;
                foreach (var key in track.keys)
                {
                    if (key.v.Length < 4) continue;
                    var angle = RestPose.AngleDeg(key.v, restQ);
                    if (angle > max) max = angle;
                }
            }
            result[i] = Math.Round(max, 1);
        }
        return result;
    }
}
