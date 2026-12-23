in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;
uniform sampler2D uDepth;
uniform mat4 uInvViewProj;    // this frame's, with the jitter (matches the depth buffer)
uniform mat4 uViewProj;       // this frame's, without the jitter
uniform mat4 uPrevViewProj;   // the previous frame's, without the jitter
uniform float uScale;         // fraction of the frame's motion that is blurred (the shutter), already adjusted to the frame rate
uniform float uMaxBlur;       // longest blur, as a fraction of the screen
uniform int uSamples;

float ign(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }

// Camera motion blur: where was this point on the previous frame? Smear the image along that path (centred on the pixel).
void main()
{
    float depth = texture(uDepth, vUV).r;
    vec4 world = uInvViewProj * vec4(vUV * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    world /= world.w;
    vec4 now = uViewProj * world;
    vec4 before = uPrevViewProj * world;
    if (before.w <= 0.0 || now.w <= 0.0) { FragColor = vec4(texture(uInput, vUV).rgb, 1.0); return; }

    vec2 velocity = (now.xy / now.w - before.xy / before.w) * 0.5 * uScale;   // in uv units
    float len = length(velocity);
    if (len > uMaxBlur) velocity *= uMaxBlur / len;

    vec3 sum = vec3(0.0);
    float jitter = ign(gl_FragCoord.xy) - 0.5;   // breaks up the banding between taps
    for (int i = 0; i < uSamples; ++i)
    {
        float t = (float(i) + 0.5 + jitter) / float(uSamples) - 0.5;
        vec2 uv = clamp(vUV + velocity * t, vec2(0.001), vec2(0.999));
        sum += texture(uInput, uv).rgb;
    }
    FragColor = vec4(sum / float(uSamples), 1.0);
}
