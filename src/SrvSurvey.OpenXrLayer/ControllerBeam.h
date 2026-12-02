#pragma once
#include "PointerInteraction.h"

namespace srvsurvey
{
// Original textured-ribbon implementation, using the standard runtime aim pose.
// Visual references and licensing boundaries are recorded in docs/research/vr-controller-beams.md.
constexpr uint32_t BeamTextureWidth = 32, BeamTextureHeight = 128;
struct BeamQuad
{
    Pose pose;
    float width, height;
};
struct StereoEyes
{
    Point3 left, right;
};
struct BeamQuadSet
{
    std::array<BeamQuad, 2> quads{};
    // 1 = shared XR_EYE_VISIBILITY_BOTH quad; 2 = per-eye [0] LEFT and [1] RIGHT quads.
    uint32_t count = 0;
};
inline float BeamDot(Point3 a, Point3 b)
{
    return a.x * b.x + a.y * b.y + a.z * b.z;
}
inline Point3 BeamCross(Point3 a, Point3 b)
{
    return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
}
inline std::optional<Point3> BeamUnit(Point3 p)
{
    float length = std::sqrt(p.x * p.x + p.y * p.y + p.z * p.z);
    if (!std::isfinite(length) || length < 0.00001f)
        return {};
    return Point3{p.x / length, p.y / length, p.z / length};
}
inline StereoEyes MakeStereoEyes(const Pose &headPose, float halfIpd = 0.032f)
{
    auto q = headPose.orientation;
    float rotationLength = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    Point3 right{1, 0, 0};
    if (std::isfinite(rotationLength) && rotationLength >= 0.00001f)
    {
        float inverseRotationLength = 1 / std::sqrt(rotationLength);
        q = {q.x * inverseRotationLength, q.y * inverseRotationLength, q.z * inverseRotationLength,
             q.w * inverseRotationLength};
        if (auto axis = BeamUnit(Rotate(q, {1, 0, 0})))
            right = *axis;
    }
    return {{headPose.position.x - right.x * halfIpd, headPose.position.y - right.y * halfIpd,
             headPose.position.z - right.z * halfIpd},
            {headPose.position.x + right.x * halfIpd, headPose.position.y + right.y * halfIpd,
             headPose.position.z + right.z * halfIpd}};
}
inline Quaternion BeamOrientation(Point3 x, Point3 y, Point3 z)
{
    float trace = x.x + y.y + z.z;
    if (trace > 0)
    {
        float s = std::sqrt(trace + 1) * 2;
        return {(y.z - z.y) / s, (z.x - x.z) / s, (x.y - y.x) / s, s * 0.25f};
    }
    if (x.x > y.y && x.x > z.z)
    {
        float s = std::sqrt(1 + x.x - y.y - z.z) * 2;
        return {s * 0.25f, (x.y + y.x) / s, (x.z + z.x) / s, (y.z - z.y) / s};
    }
    if (y.y > z.z)
    {
        float s = std::sqrt(1 + y.y - x.x - z.z) * 2;
        return {(x.y + y.x) / s, s * 0.25f, (y.z + z.y) / s, (z.x - x.z) / s};
    }
    float s = std::sqrt(1 + z.z - x.x - y.y) * 2;
    return {(x.z + z.x) / s, (y.z + z.y) / s, s * 0.25f, (x.y - y.x) / s};
}
inline std::optional<BeamQuad> MakeBeamQuadFacing(Quaternion normalizedAim, Point3 direction, Point3 center,
                                                  float height, Point3 towardTarget)
{
    auto x = BeamUnit(BeamCross(direction, towardTarget));
    if (!x)
        x = BeamUnit(Rotate(normalizedAim, {1, 0, 0}));
    if (!x)
        return {};
    auto normal = BeamUnit(BeamCross(*x, direction));
    if (!normal || !std::isfinite(center.x) || !std::isfinite(center.y) || !std::isfinite(center.z))
        return {};
    auto orientation = BeamOrientation(*x, direction, *normal);
    float inverseLength = 1 / std::sqrt(orientation.x * orientation.x + orientation.y * orientation.y +
                                        orientation.z * orientation.z + orientation.w * orientation.w);
    if (!std::isfinite(inverseLength))
        return {};
    orientation = {orientation.x * inverseLength, orientation.y * inverseLength, orientation.z * inverseLength,
                   orientation.w * inverseLength};
    return BeamQuad{{orientation, center}, 0.006f, height};
}
inline std::optional<BeamQuad> MakeBeamQuad(const PointerUpdate::Beam &beam, Point3 eye)
{
    constexpr float startOffset = 0.025f;
    auto q = beam.aim.orientation;
    float rotationLength = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    if (!std::isfinite(beam.distance) || beam.distance <= startOffset || beam.distance > 100 ||
        !std::isfinite(rotationLength) || rotationLength < 0.00001f || !std::isfinite(eye.x) || !std::isfinite(eye.y) ||
        !std::isfinite(eye.z))
        return {};
    float inverseRotationLength = 1 / std::sqrt(rotationLength);
    q = {q.x * inverseRotationLength, q.y * inverseRotationLength, q.z * inverseRotationLength,
         q.w * inverseRotationLength};
    auto direction = BeamUnit(Rotate(q, {0, 0, -1}));
    if (!direction)
        return {};
    Point3 center{beam.aim.position.x + direction->x * (beam.distance + startOffset) * 0.5f,
                  beam.aim.position.y + direction->y * (beam.distance + startOffset) * 0.5f,
                  beam.aim.position.z + direction->z * (beam.distance + startOffset) * 0.5f};
    Point3 towardEye{eye.x - center.x, eye.y - center.y, eye.z - center.z};
    return MakeBeamQuadFacing(q, *direction, center, beam.distance - startOffset, towardEye);
}
inline BeamQuadSet MakeStereoBeamQuads(const PointerUpdate::Beam &beam, const StereoEyes &eyes,
                                       bool allowStereoSplit = true)
{
    constexpr float startOffset = 0.025f;
    auto q = beam.aim.orientation;
    float rotationLength = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    if (!std::isfinite(beam.distance) || beam.distance <= startOffset || beam.distance > 100 ||
        !std::isfinite(rotationLength) || rotationLength < 0.00001f || !std::isfinite(eyes.left.x) ||
        !std::isfinite(eyes.left.y) || !std::isfinite(eyes.left.z) || !std::isfinite(eyes.right.x) ||
        !std::isfinite(eyes.right.y) || !std::isfinite(eyes.right.z))
        return {};
    float inverseRotationLength = 1 / std::sqrt(rotationLength);
    q = {q.x * inverseRotationLength, q.y * inverseRotationLength, q.z * inverseRotationLength,
         q.w * inverseRotationLength};
    auto direction = BeamUnit(Rotate(q, {0, 0, -1}));
    if (!direction)
        return {};
    Point3 center{beam.aim.position.x + direction->x * (beam.distance + startOffset) * 0.5f,
                  beam.aim.position.y + direction->y * (beam.distance + startOffset) * 0.5f,
                  beam.aim.position.z + direction->z * (beam.distance + startOffset) * 0.5f};
    float height = beam.distance - startOffset;
    auto projectPerp = [&](Point3 eye) -> std::optional<Point3> {
        Point3 delta{eye.x - center.x, eye.y - center.y, eye.z - center.z};
        float along = BeamDot(delta, *direction);
        return BeamUnit(
            {delta.x - direction->x * along, delta.y - direction->y * along, delta.z - direction->z * along});
    };
    auto leftPerp = projectPerp(eyes.left);
    auto rightPerp = projectPerp(eyes.right);
    std::optional<Point3> bisector;
    float stereoCosine = -1.0f;
    if (leftPerp && rightPerp)
    {
        bisector = BeamUnit({leftPerp->x + rightPerp->x, leftPerp->y + rightPerp->y, leftPerp->z + rightPerp->z});
        if (bisector)
            stereoCosine = std::min(BeamDot(*leftPerp, *bisector), BeamDot(*rightPerp, *bisector));
    }
    // Use one shared quad whenever both eyes view its front face comfortably (<= 60 degrees off normal).
    if (bisector && stereoCosine >= 0.5f)
    {
        if (auto shared = MakeBeamQuadFacing(q, *direction, center, height, *bisector))
            return {{{*shared, {}}}, 1};
        return {};
    }
    if (allowStereoSplit)
    {
        auto leftQuad = MakeBeamQuadFacing(q, *direction, center, height,
                                           {eyes.left.x - center.x, eyes.left.y - center.y, eyes.left.z - center.z});
        auto rightQuad = MakeBeamQuadFacing(q, *direction, center, height,
                                            {eyes.right.x - center.x, eyes.right.y - center.y, eyes.right.z - center.z});
        if (leftQuad && rightQuad)
            return {{{*leftQuad, *rightQuad}}, 2};
    }
    if (bisector && stereoCosine > 0.001f)
    {
        if (auto shared = MakeBeamQuadFacing(q, *direction, center, height, *bisector))
            return {{{*shared, {}}}, 1};
    }
    Point3 midpoint{(eyes.left.x + eyes.right.x) * 0.5f, (eyes.left.y + eyes.right.y) * 0.5f,
                    (eyes.left.z + eyes.right.z) * 0.5f};
    if (auto fallback = MakeBeamQuadFacing(q, *direction, center, height,
                                           {midpoint.x - center.x, midpoint.y - center.y, midpoint.z - center.z}))
        return {{{*fallback, {}}}, 1};
    return {};
}
inline const std::array<uint8_t, BeamTextureWidth * BeamTextureHeight * 4> &BeamPixels(uint32_t state)
{
    static const auto textures = [] {
        std::array<std::array<uint8_t, BeamTextureWidth * BeamTextureHeight * 4>, 3> result{};
        for (uint32_t color = 0; color < result.size(); ++color)
            for (uint32_t y = 0; y < BeamTextureHeight; ++y)
                for (uint32_t x = 0; x < BeamTextureWidth; ++x)
                {
                    // Texture top is the far end (+Y): taper toward the target, soften the
                    // controller origin and fade the un-targeted ray into free space.
                    float along = static_cast<float>(y) / (BeamTextureHeight - 1);
                    float radius = 0.18f + along * 0.30f;
                    float side = std::abs((static_cast<float>(x) + 0.5f) / BeamTextureWidth - 0.5f);
                    float edge = std::clamp((radius - side) * 12, 0.0f, 1.0f);
                    float fade = std::clamp((1 - along) * 12, 0.0f, 1.0f) *
                                 (color == 0 ? std::clamp(along * 5, 0.0f, 1.0f) : 1.0f);
                    size_t offset = static_cast<size_t>(y * BeamTextureWidth + x) * 4;
                    result[color][offset] = color == 0 ? 210 : (color == 1 ? 32 : 180);
                    result[color][offset + 1] = color == 0 ? 225 : (color == 1 ? 200 : 240);
                    result[color][offset + 2] = 255;
                    result[color][offset + 3] = static_cast<uint8_t>(edge * fade * (color == 0 ? 150 : 230));
                }
        return result;
    }();
    return textures[std::min(state, 2u)];
}
inline uint32_t BeamState(const PointerUpdate::Beam &beam)
{
    return beam.pressed ? 2u : (beam.hovered ? 1u : 0u);
}
inline uint32_t PointerReticleBudget(uint32_t availableLayers)
{
    // Match managed panel capacity: reserve the reticle, then use spare slots for beams.
    return availableLayers > 1 ? 1u : 0u;
}
} // namespace srvsurvey
