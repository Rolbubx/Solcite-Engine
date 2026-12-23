in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the scene
uniform sampler2D uGi;      // the blurred bounced light
uniform float uIntensity;
uniform float uColorBleed;  // 0 = white bounce, 1 = tinted by the receiving surface's own colour

// Where irradiance probes (SAAIL or a volume) already give bounced light: less is added there
uniform bool uVolume;
uniform sampler2D uDepth;
uniform mat4 uInvViewProj;
uniform vec3 uGiCenter;     // the box they serve, as in gi_probes.glsl
uniform vec3 uGiHalf;
uniform vec3 uGiFade;
uniform float uInVolume;    // share kept inside

void main()
{
    vec3 scene = texture(uInput, vUV).rgb;
    vec3 gi = texture(uGi, vUV).rgb;

    // No albedo buffer: the lit colour's hue stands in for the surface colour (a red wall takes red bounces best)
    float luma = dot(scene, vec3(0.2126, 0.7152, 0.0722));
    vec3 hue = clamp(scene / max(luma, 0.05), 0.0, 2.0);
    vec3 albedo = mix(vec3(0.5), hue * 0.5, uColorBleed);

    float share = 1.0;
    if (uVolume)
    {
        vec4 p = uInvViewProj * vec4(vec3(vUV, texture(uDepth, vUV).r) * 2.0 - 1.0, 1.0);
        vec3 world = p.xyz / p.w;
        vec3 outside = max(abs(world - uGiCenter) - uGiHalf, vec3(0.0)) / uGiFade;
        share = mix(1.0, uInVolume, 1.0 - clamp(max(outside.x, max(outside.y, outside.z)), 0.0, 1.0));
    }

    FragColor = vec4(scene + gi * albedo * uIntensity * share, 1.0);
}
