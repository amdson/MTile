using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Optional contribution from an authored stance. It can paint the body even
// when the gait owns support. Only a successful claim can add a height target.
internal sealed class ChargeSupportClip
{
    private readonly SampleSupportPose _sample;
    private readonly SoftGroundContactConstraint _chargeGround = new();
    private readonly int[] _supportBones = new int[2];
    private readonly int _supportBoneCount;
    public int Bone { get; private set; } = -1;
    public float FloorY { get; private set; }

    public ChargeSupportClip(Skeleton rig, SampleSupportPose sample)
    {
        _sample = sample;
        int n = 0;
        if (rig.Points != null)
            foreach (var pt in rig.Points)
                if (string.Equals(pt.Role, "support", StringComparison.OrdinalIgnoreCase) && n < _supportBones.Length)
                {
                    int b = rig.IndexOf(pt.Bone);
                    if (b >= 0) _supportBones[n++] = b;
                }
        if (n == 0)
            foreach (var name in new[] { "leg_l_lower", "leg_r_lower" })
            {
                int b = rig.IndexOf(name);
                if (b >= 0 && n < _supportBones.Length) _supportBones[n++] = b;
            }
        _supportBoneCount = n;
    }

    public void Evaluate(AnimationDocument motion, float time, float weight,
                         in CharacterAnimSample s, FrameInputs frame)
    {
        if (motion == null || _supportBoneCount == 0 || s.Chunks == null || !s.Grounded ||
            s.GroundGap > GroundLocomotionDriver.PreContactGap || s.HitRecoil ||
            s.Tag != AnimTag.None || MathF.Abs(s.Velocity.X) > GroundLocomotionDriver.WalkSpeedThreshold ||
            weight <= 1e-3f || !frame.Available(VisualResource.FootSupportPlan))
        {
            Bone = -1;
            return;
        }

        var pose = _sample(motion, time, easeStretch: false);
        float expectedFloorY = s.Position.Y + 2f * PlayerCharacter.Radius + s.GroundGap;
        Span<SupportSegment> treads = stackalloc SupportSegment[16];

        int bestBone = -1;
        float bestFloorY = 0f;
        float bestScore = float.MaxValue;
        for (int i = 0; i < _supportBoneCount; i++)
        {
            int b = _supportBones[i];
            Vector2 foot = pose.WorldOf(b).Translation;
            if (!TryFindReliableTread(s.Chunks, foot, expectedFloorY, s.Position.Y, treads,
                                      out float treadY, out float lipPenalty))
                continue;

            float gap = MathF.Abs(treadY - foot.Y);
            float floorDev = MathF.Abs(treadY - expectedFloorY);
            float score = gap + 1.5f * floorDev + lipPenalty;
            if (b == Bone) score -= 3f;
            if (score < bestScore)
            {
                bestScore = score;
                bestBone = b;
                bestFloorY = treadY;
            }
        }

        if (bestBone < 0 || !frame.TryAcquire(VisualResource.FootSupportPlan))
        {
            Bone = -1;
            return;
        }

        Bone = bestBone;
        FloorY = bestFloorY;
        _chargeGround.Bones[0] = bestBone;
        _chargeGround.Count = 1;
        _chargeGround.FloorY = bestFloorY;
        _chargeGround.Weight = weight;
        frame.Constraints.Add(_chargeGround);
    }

    private static bool TryFindReliableTread(ChunkMap chunks, Vector2 foot, float expectedFloorY,
                                             float bodyY, Span<SupportSegment> treads,
                                             out float treadY, out float lipPenalty)
    {
        treadY = 0f;
        lipPenalty = 0f;
        int n = SupportQuery.QueryTreads(chunks, new Vector2(foot.X, expectedFloorY),
                                         Chunk.TileSize * 1.5f, treads);
        if (n <= 0) return false;

        const float MaxFloorDev  = 10f;
        const float MaxDropBelow = 14f;
        const float MaxRiseAbove = 4f;
        const float LipSlop      = 1.5f;

        bool found = false;
        float bestMetric = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            ref readonly var seg = ref treads[i];
            if (seg.Y < bodyY) continue;
            float floorDev = MathF.Abs(seg.Y - expectedFloorY);
            if (floorDev > MaxFloorDev) continue;
            float dy = seg.Y - foot.Y;
            if (dy < -MaxRiseAbove || dy > MaxDropBelow) continue;

            float dxOut = foot.X < seg.X0 ? seg.X0 - foot.X
                        : foot.X > seg.X1 ? foot.X - seg.X1
                        : 0f;
            if (dxOut > LipSlop) continue;

            float pen = dxOut * 4f;
            if (seg.CornerL && foot.X - seg.X0 < 2f) pen += 2f - MathF.Max(0f, foot.X - seg.X0);
            if (seg.CornerR && seg.X1 - foot.X < 2f) pen += 2f - MathF.Max(0f, seg.X1 - foot.X);

            float metric = floorDev + MathF.Abs(dy) * 0.5f + pen;
            if (metric < bestMetric)
            {
                bestMetric = metric;
                treadY = seg.Y;
                lipPenalty = pen;
                found = true;
            }
        }
        return found;
    }
}
