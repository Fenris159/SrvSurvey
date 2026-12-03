#pragma once
#include "ControllerBeam.h"
#include "FrameProtocol.h"
#include <openxr/openxr.h>

namespace srvsurvey
{
inline constexpr Descriptor BeamImageDescriptor{.width = BeamTextureWidth,
                                                .height = BeamTextureHeight,
                                                .length = BeamTextureWidth * BeamTextureHeight * 4,
                                                .alpha = 1};

inline XrCompositionLayerQuad MakeBeamLayer(const BeamQuad &geometry, XrSpace space, XrSwapchain swapchain,
                                            XrEyeVisibility eyeVisibility = XR_EYE_VISIBILITY_BOTH)
{
    XrCompositionLayerQuad quad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    quad.layerFlags =
        XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT | XR_COMPOSITION_LAYER_UNPREMULTIPLIED_ALPHA_BIT;
    quad.space = space;
    quad.eyeVisibility = eyeVisibility;
    quad.subImage.swapchain = swapchain;
    quad.subImage.imageRect.extent = {BeamTextureWidth, BeamTextureHeight};
    const auto &pose = geometry.pose;
    quad.pose = {{pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w},
                 {pose.position.x, pose.position.y, pose.position.z}};
    quad.size = {geometry.width, geometry.height};
    return quad;
}

struct BeamLayerSet
{
    std::array<XrCompositionLayerQuad, 2> layers{};
    uint32_t count = 0;
};

inline BeamLayerSet MakeBeamLayers(const BeamQuadSet &geometry, XrSpace space, XrSwapchain swapchain)
{
    BeamLayerSet result{};
    if (geometry.count == 1)
    {
        result.layers[0] = MakeBeamLayer(geometry.quads[0], space, swapchain, XR_EYE_VISIBILITY_BOTH);
        result.count = 1;
    }
    else if (geometry.count == 2)
    {
        result.layers[0] = MakeBeamLayer(geometry.quads[0], space, swapchain, XR_EYE_VISIBILITY_LEFT);
        result.layers[1] = MakeBeamLayer(geometry.quads[1], space, swapchain, XR_EYE_VISIBILITY_RIGHT);
        result.count = 2;
    }
    return result;
}
} // namespace srvsurvey
