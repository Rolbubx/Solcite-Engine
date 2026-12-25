in vec2 vUv;
in vec4 vColor;
in float vViewDepth;
in vec3 vWorld;
out vec4 FragColor;

uniform bool uTextured;
uniform sampler2D uTexture;
uniform sampler2D uDepth;       // the solid scene's
uniform vec2 uScreenSize;
uniform float uNear;
uniform float uFar;
uniform float uSoftness;
uniform vec3 uLight;            // what the particle's colour is multiplied by
uniform vec3 uViewPos;
uniform float uFogDensity;
uniform vec3 uFogColor;

void main()
{
    vec4 color = vColor;
    if (uTextured) color *= texture(uTexture, vUv);
    else color.a *= smoothstep(0.5, 0.1, length(vUv - 0.5));

    if (uSoftness > 0.0)
    {
        float z = texture(uDepth, gl_FragCoord.xy / uScreenSize).r * 2.0 - 1.0;
        float scene = 2.0 * uNear * uFar / (uFar + uNear - z * (uFar - uNear));
        color.a *= clamp((scene - vViewDepth) / uSoftness, 0.0, 1.0);
    }
    if (color.a <= 0.002) discard;

    color.rgb *= uLight;
    if (uFogDensity > 0.0)
    {
        float density = uFogDensity * exp(-0.02 * max(vWorld.y, 0.0));
        color.rgb = mix(color.rgb, uFogColor, 1.0 - exp(-length(uViewPos - vWorld) * density));
    }
    FragColor = color;
}
