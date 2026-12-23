// Temporal accumulation of the cloud pass (CloudPass): this frame's noisy march blended with the previous result,
// found where the same direction of the sky was on screen last frame. The history is held to the colours around
// the pixel (variance clipping), so moving clouds and a turning camera leave no ghosts.
in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uCurrent;      // this frame's march (rgb scattered, a transmittance)
uniform sampler2D uHistory;      // the accumulated result of the previous frame
uniform mat4 uInvViewProj;       // this frame: screen -> direction (no translation)
uniform mat4 uPrevViewProj;      // last frame: direction -> screen
uniform vec2 uTexel;             // 1 / size of the cloud buffers
uniform float uBlend;            // weight of the new frame
uniform bool uValid;             // false: no usable history (first frame, resize, jump)

void main()
{
    vec4 current = texture(uCurrent, vUV);
    if (!uValid) { FragColor = current; return; }

    // The sky is at infinity: only the camera's rotation moves it on screen
    vec4 far = uInvViewProj * vec4(vUV * 2.0 - 1.0, 1.0, 1.0);
    vec3 dir = normalize(far.xyz / far.w);
    vec4 prev = uPrevViewProj * vec4(dir, 0.0);
    vec2 prevUV = prev.xy / prev.w * 0.5 + 0.5;
    if (prev.w <= 0.0 || any(lessThan(prevUV, vec2(0.0))) || any(greaterThan(prevUV, vec2(1.0))))
    {
        FragColor = current;
        return;
    }
    vec4 history = texture(uHistory, prevUV);

    // Mean and spread of the 3x3 neighbourhood of this frame's march
    vec4 m1 = vec4(0.0), m2 = vec4(0.0);
    for (int y = -1; y <= 1; ++y)
    for (int x = -1; x <= 1; ++x)
    {
        vec4 s = texture(uCurrent, vUV + vec2(x, y) * uTexel);
        m1 += s;
        m2 += s * s;
    }
    m1 /= 9.0;
    m2 /= 9.0;
    vec4 sigma = sqrt(max(m2 - m1 * m1, 0.0));
    history = clamp(history, m1 - 1.5 * sigma, m1 + 1.5 * sigma);

    FragColor = mix(history, current, uBlend);
}
