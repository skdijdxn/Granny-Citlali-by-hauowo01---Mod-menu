# PrimoToon adaptation for Citlali / Granny

Based on the user-supplied PrimoToon-main.zip, upstream:
https://github.com/festivities/PrimoToon

Upstream copyright and GPL-3.0 license are preserved in Assets/PrimoToon/LICENSE.
The source files here correspond to the rebuilt primotoon.bundle in ../build.

Local shader changes:

- Point/spot lighting uses the surface-to-light direction, so translating a
  model and light together no longer changes shading.
- Direction calculations use float precision, safe normalization, and xyz
  rather than normalizing the point light's homogeneous w component.
- Specular NdotH is saturated before fractional exponentiation.
- Shadow ramp width is bounded away from zero for authored vertex G=0.
- The day/night toggle consistently uses 0=day, 1=night with or without ramps.
- Shader outputs and optional debug buffers are explicitly initialized.
- Granny keeps its Gamma project setting. `_GrannyGammaWorkflow=1` locally
  decodes color texture RGB and color/light uniforms into Linear, performs
  shading, then encodes final RGB for the Gamma framebuffer. Alpha, normal
  maps, lightmaps, face SDF, masks, specular ramps, dissolve and pattern data
  remain numeric data. Set the property to 0 when using a Linear host.
- `_GrannyBoundEnvironment=1` limits the environmental tint's largest channel
  to 1 while preserving hue and dimming. This prevents Granny's HDR lights
  bleaching toon albedo, without changing other game shaders or lighting.
- Point-light attenuation has a finite epsilon at zero; the fourth point
  light now uses its own position instead of the third light's position.
- The exposed `_ZTest` setting now controls depth testing. ShadowCaster
  explicitly writes depth with LEqual independently of the forward material
  setting, and uses Unity's shadow-caster output macros for directional,
  spot and point shadow formats. UV channels avoid the cube shadow vector.
- Native ForwardAdd and AutoLight coordinates preserve point/spot/directional
  light selection, attenuation and received shadows. The direct toon delta
  uses an encoded output difference in Gamma so additive lights do not add
  the character's ambient/base color repeatedly. Shared inline repeat/clamp
  sampler states keep the native shadowed light variants within D3D11's
  sixteen-sampler limit.

Editor validation extracts the actual helper source into a GPU shader and
reads a floating-point render target. Original code reproduces the translated
point-light regression; corrected code passes five direction/fallback cases.
The build targets Windows x64 Direct3D11 / Gamma using Unity 6000.2.2f1.
GPU color checks exercise the actual bicubic/color/environment helpers and
include runtime-equivalent RGBA32 sRGB textures, color/data alpha retention,
half linear lighting, HDR tint bounds, no-light zero attenuation, and a
Linear-host bypass. Separate probe passes avoid an FXC internal error caused
by combining all those cases in one runtime branch tree.
The focused depth regression renders the actual ForwardBase/ShadowCaster
passes before a transparent quad placed behind the mesh. It reproduces
see-through at `_ZWrite=0`, verifies correct opaque occlusion at 1 against an
Unlit/Color control, and checks the caster always writes depth.
An actual perspective Camera regression checks both Forward and Deferred
rendering paths with an opaque Standard cabinet and a transparent quad behind
the PrimoToon surface. It verifies opaque output and camera eye-depth for the
forward-only surface in each path, including Depth/MotionVectors mode.
The native lighting regression reproduces the old static spotlight shading
when ForwardAdd is disabled, verifies lit-side movement for real Spot, Point
and Directional lights, receives a ShadowsOnly blocker, and casts the model's
shadow onto a Standard receiver. The builder preserves these native light,
shadow and fog variants explicitly before validating the output bundle.
The built-in `com.unity.modules.assetbundle` package must remain enabled;
without it Unity can return success while omitting the bundle's container.
The builder reloads its output and verifies both named assets before success.

The model exporter separately needs to reverse triangle winding after its
coordinate-system reflection. That fix belongs to the runtime/model loader;
it is not hidden in the shader's cull mode.

Runtime integration: Granny gameplay uses the legacy PostProcessing v1 AO
with Deferred G-buffer inputs, while PrimoToon renders in Forward passes.
This composites background AO patterns over the otherwise opaque character.
The companion CitlaliRenderCompatibility plugin enables the existing
forceForwardCompatibility flag on the runtime profile for relevant Deferred
Game cameras. AO then uses depth/normals including Forward opaque objects.
It retains intensity/radius and other effects, owns only the changed flag,
and restores it when no qualified camera/Citlali remains. Menu AO is off.
The actual bedroom reproduction became clean with the automatic flag while
native cast shadows remained visible. No new shader blend workaround or
global Forward camera override is needed.
