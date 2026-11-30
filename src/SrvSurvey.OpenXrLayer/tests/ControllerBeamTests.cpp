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
