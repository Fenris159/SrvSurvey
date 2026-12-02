#include "../ControllerBeam.h"
#include <iostream>
#include <stdexcept>
using namespace srvsurvey;
namespace
{
void Require(bool value, const char *message)
{
    if (!value)
        throw std::runtime_error(message);
}
bool Near(float a, float b)
{
    return std::abs(a - b) < 0.00001f;
}
} // namespace
int main()
{
    try
    {
        PointerInteraction pointer;
        std::array<ControllerSample, 2> hands{};
        hands[0].valid = hands[1].valid = true;
        hands[0].pose.position.x = -0.2f;
        hands[1].pose.position.x = 0.2f;
        auto update = pointer.Update(true, hands, {}, 1);
        Require(update.beams.size() == 2 && update.beams[0].aim.position.x == 0.2f && update.beams[0].distance == 3 &&
                    !update.beams[0].hovered && !update.cursor,
                "Both tracked controllers provide free-space guides before a panel is hit");
        PointerSurface panel{1, {{}, {0, 0, -2}}, 2, 1};
        update = pointer.Update(true, hands, {&panel, 1}, 2);
        Require(update.beams[0].hovered && update.beams[0].distance == 2 && BeamState(update.beams[0]) == 1,
                "A hovered guide ends on its actual pointer target");
        hands[0].buttons = 1;
        update = pointer.Update(true, hands, {&panel, 1}, 3);
        Require(update.beams[0].aim.position.x == -0.2f && BeamState(update.beams[0]) == 2,
                "The pressing controller gets the first decoration slot and pressed feedback");
        // While hand 0 holds capture on the panel, hand 1 aimed at the same panel must stay clipped rather than
        // shooting a 3-metre miss through the panel.
        update = pointer.Update(true, hands, {&panel, 1}, 3.5);
        Require(update.beams.size() == 2 && update.beams[0].aim.position.x == -0.2f &&
                    Near(update.beams[0].distance, 2.0f) && BeamState(update.beams[0]) == 2 &&
                    update.beams[1].aim.position.x == 0.2f && Near(update.beams[1].distance, 2.0f) &&
                    update.beams[1].hovered && !update.beams[1].pressed,
                "Secondary hand guide stays clipped to hovered panel during primary-hand drag capture");
        // Pressing the secondary hand during primary capture must not steal focus or show pressed state.
        hands[1].buttons = 1;
        update = pointer.Update(true, hands, {&panel, 1}, 3.6);
        Require(update.beams.size() == 2 && update.beams[0].aim.position.x == -0.2f &&
                    Near(update.beams[1].distance, 2.0f) && update.beams[1].hovered && !update.beams[1].pressed,
                "Secondary hand stays clipped and unpressed while primary hand holds capture");
        hands[1].buttons = 0;
        hands[0].valid = false;
        update = pointer.Update(true, hands, {}, 4);
        Require(update.beams.size() == 1 && update.beams[0].aim.position.x == 0.2f,
                "Tracking loss immediately removes that hand's guide");
        Require(pointer.Update(false, hands, {&panel, 1}, 5).beams.empty(), "Mode off removes all guides");

        auto quad = MakeBeamQuad({{}, 2, true, false}, {0.2f, 0, 0});
        Require(quad && Near(quad->pose.position.z, -1.0125f) && Near(quad->height, 1.975f),
                "Beam spans from 2.5cm ahead of the controller to the target at two metres");
        Point3 along = Rotate(quad->pose.orientation, {0, 1, 0});
        Point3 facing = Rotate(quad->pose.orientation, {0, 0, 1});
        Require(Near(along.x, 0) && Near(along.y, 0) && Near(along.z, -1) && facing.x > 0.99f,
                "Ribbon follows aim while facing the viewer from either hand");
        quad = MakeBeamQuad({{{0, 0.70710678f, 0, 0.70710678f}, {1, 1, 1}}, 2, true, false}, {1, 2, 1});
        Require(quad && Near(quad->pose.position.x, -0.0125f) && Near(quad->pose.position.z, 1),
                "Rotated controller rays retain world-space endpoints");
        quad = MakeBeamQuad({{{0, 1.41421356f, 0, 1.41421356f}, {1, 1, 1}}, 2, true, false}, {1, 2, 1});
        Require(quad && Near(quad->pose.position.x, -0.0125f) && Near(quad->pose.position.z, 1),
                "Non-unit source poses are normalized before calculating world-space endpoints");
        auto rotation = quad->pose.orientation;
        Require(
            Near(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w,
                 1),
            "Submitted quad orientations are unit quaternions as required by OpenXR");
        Require(MakeBeamQuad({{}, 2, false, false}, {}).has_value(), "Collinear eyes retain a stable fallback plane");
        Require(!MakeBeamQuad({{}, 0.01f, false, false}, {}), "Do not draw behind the controller origin");

        // Stereo visibility: eye-level centerline aiming passes between the two eyes, so one midpoint quad would be
        // back-face culled in the right eye; per-eye quads keep both eyes front-facing.
        StereoEyes ipd64{{-0.032f, 0, 0}, {0.032f, 0, 0}};
        PointerUpdate::Beam centerlineBeam{{{0, 0, 0, 1}, {0.02f, 0, -0.5f}}, 2.0f, true, false};
        auto stereo = MakeStereoBeamQuads(centerlineBeam, ipd64, /*allowStereoSplit=*/true);
        Require(stereo.count == 2, "Eye-level centerline beam splits into left and right stereo quads");
        auto checkFrontFacing = [](const BeamQuad &q, Point3 eye) {
            Point3 normal = Rotate(q.pose.orientation, {0, 0, 1});
            Point3 toEye{eye.x - q.pose.position.x, eye.y - q.pose.position.y, eye.z - q.pose.position.z};
            return BeamDot(normal, toEye) > 0.005f;
        };
        Require(checkFrontFacing(stereo.quads[0], ipd64.left) && checkFrontFacing(stereo.quads[1], ipd64.right),
                "Per-eye centerline quads are front-facing in both left and right eyes");
        for (uint32_t i = 0; i < stereo.count; ++i)
        {
            auto r = stereo.quads[i].pose.orientation;
            Require(Near(r.x * r.x + r.y * r.y + r.z * r.z + r.w * r.w, 1),
                    "Stereo quad orientations are unit quaternions");
        }

        // Exact collinear centerline (0, 0, -0.5) also splits cleanly into both front-facing eyes.
        PointerUpdate::Beam exactCenter{{{0, 0, 0, 1}, {0, 0, -0.5f}}, 2.0f, true, false};
        auto exactStereo = MakeStereoBeamQuads(exactCenter, ipd64, true);
        Require(exactStereo.count == 2 && checkFrontFacing(exactStereo.quads[0], ipd64.left) &&
                    checkFrontFacing(exactStereo.quads[1], ipd64.right),
                "Exact midpoint-collinear beam stays visible to both eyes");
        Require(MakeStereoBeamQuads(centerlineBeam, ipd64, /*allowStereoSplit=*/false).count == 0 &&
                    MakeStereoBeamQuads(exactCenter, ipd64, /*allowStereoSplit=*/false).count == 0,
                "Single-slot fallback omits beams that have no shared front-facing stereo plane");

        // Grazing near-eye-level beam (5 mm above eye level) also splits when budget allows, and uses a both-eye
        // bisector when only one slot remains.
        PointerUpdate::Beam grazingBeam{{{0, 0, 0, 1}, {0.02f, 0.005f, -0.5f}}, 2.0f, true, false};
        auto grazingStereo = MakeStereoBeamQuads(grazingBeam, ipd64, true);
        Require(grazingStereo.count == 2 && checkFrontFacing(grazingStereo.quads[0], ipd64.left) &&
                    checkFrontFacing(grazingStereo.quads[1], ipd64.right),
                "Grazing eye-level beam splits into full-width stereo quads");
        auto grazingSingle = MakeStereoBeamQuads(grazingBeam, ipd64, false);
        Require(grazingSingle.count == 1 &&
                    BeamDot(Rotate(grazingSingle.quads[0].pose.orientation, {0, 0, 1}),
                            {ipd64.left.x - grazingSingle.quads[0].pose.position.x,
                             ipd64.left.y - grazingSingle.quads[0].pose.position.y,
                             ipd64.left.z - grazingSingle.quads[0].pose.position.z}) > 0 &&
                    BeamDot(Rotate(grazingSingle.quads[0].pose.orientation, {0, 0, 1}),
                            {ipd64.right.x - grazingSingle.quads[0].pose.position.x,
                             ipd64.right.y - grazingSingle.quads[0].pose.position.y,
                             ipd64.right.z - grazingSingle.quads[0].pose.position.z}) > 0,
                "Single-slot fallback uses angle bisector so grazing beams remain front-facing in both eyes");

        // Normal hand pose well below/beside eye level uses one shared BOTH-eye quad without wasting layer budget.
        PointerUpdate::Beam waistBeam{{{0, 0, 0, 1}, {0.2f, -0.3f, -0.3f}}, 2.0f, true, false};
        auto sharedStereo = MakeStereoBeamQuads(waistBeam, ipd64, true);
        Require(sharedStereo.count == 1 && checkFrontFacing(sharedStereo.quads[0], ipd64.left) &&
                    checkFrontFacing(sharedStereo.quads[0], ipd64.right),
                "Off-axis hand pose uses one shared quad front-facing to both eyes");

        // Rotated head pose derives left/right eye offsets along the rotated head +X axis.
        StereoEyes yawedEyes = MakeStereoEyes({{0, 0.70710678f, 0, 0.70710678f}, {1, 2, 3}}, 0.032f);
        Require(Near(yawedEyes.left.x, 1) && Near(yawedEyes.left.z, 3.032f) && Near(yawedEyes.right.x, 1) &&
                    Near(yawedEyes.right.z, 2.968f),
                "MakeStereoEyes transforms inter-ocular offsets by head orientation");

        const auto &idle = BeamPixels(0);
        const auto &hover = BeamPixels(1);
        Require(idle[16 * 4 + 3] == 0 && idle[((127 * 32) + 16) * 4 + 3] == 0, "Free-space beams fade at both ends");
        Require(hover[((64 * 32) + 16) * 4] == 32 && hover[((64 * 32) + 16) * 4 + 3] == 230 &&
                    hover[(64 * 32) * 4 + 3] == 0,
                "Hover beam has a cyan core and transparent edges");
        Require(PointerReticleBudget(1) == 0 && PointerReticleBudget(2) == 1 && PointerReticleBudget(3) == 1 &&
                    PointerReticleBudget(4) == 1,
                "Reserve only the reticle so optional guides never displace advertised panels");
        std::cout << "Controller beams, geometry, textures, mode and tracking lifecycle passed\n";
        return 0;
    }
    catch (const std::exception &e)
    {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
