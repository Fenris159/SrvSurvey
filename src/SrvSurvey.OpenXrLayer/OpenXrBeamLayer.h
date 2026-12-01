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

inline XrCompositionLayerQuad MakeBeamLayer(const BeamQuad &geometry, XrSpace space, XrSwapchain swapchain)
{
    XrCompositionLayerQuad quad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    quad.layerFlags =
        XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT | XR_COMPOSITION_LAYER_UNPREMULTIPLIED_ALPHA_BIT;
    quad.space = space;
    quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
    quad.subImage.swapchain = swapchain;
    quad.subImage.imageRect.extent = {BeamTextureWidth, BeamTextureHeight};
    const auto &pose = geometry.pose;
    quad.pose = {{pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w},
                 {pose.position.x, pose.position.y, pose.position.z}};
    quad.size = {geometry.width, geometry.height};
    return quad;
}
} // namespace srvsurvey
