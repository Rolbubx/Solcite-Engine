in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;     // this frame, drawn with a sub-pixel jitter
uniform sampler2D uDepth;
uniform sampler2D uHistory;   // the previous result
uniform vec2 uTexel;
uniform mat4 uInvViewProj;        // this frame's, with the jitter (it matches the depth buffer)
uniform mat4 uViewProj;           // this frame's, without the jitter
uniform mat4 uPrevViewProj;       // the previous frame's, without the jitter
uniform float uBlend;             // weight of the new frame (0.1 = a long, smooth history)
uniform float uClip;              // how far from the neighbourhood the history may be (in standard deviations)
uniform bool uValid;              // false on the first frame and after a resize

// Colours are blended in a tone-mapped space, so a very bright pixel cannot dominate and flicker
vec3 toWork(vec3 c) { return c / (1.0 + dot(c, vec3(0.2126, 0.7152, 0.0722))); }
vec3 fromWork(vec3 c) { return c / max(1.0 - dot(c, vec3(0.2126, 0.7152, 0.0722)), 0.02); }

vec3 current(vec2 uv) { return toWork(max(texture(uInput, uv).rgb, vec3(0.0))); }

// Catmull-Rom filtered history (5 bilinear taps): bilinear alone blurs a little more every frame
vec3 history(vec2 uv)
{
    vec2 size = 1.0 / uTexel;
    vec2 pos = uv * size;
    vec2 tc1 = floor(pos - 0.5) + 0.5;
    vec2 f = pos - tc1;
    vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    vec2 w3 = f * f * (-0.5 + 0.5 * f);
    vec2 w12 = w1 + w2;
    vec2 tc0 = (tc1 - 1.0) * uTexel;
    vec2 tc3 = (tc1 + 2.0) * uTexel;
    vec2 tc12 = (tc1 + w2 / w12) * uTexel;

    vec3 c = texture(uHistory, vec2(tc12.x, tc0.y)).rgb * (w12.x * w0.y)
           + texture(uHistory, vec2(tc0.x, tc12.y)).rgb * (w0.x * w12.y)
           + texture(uHistory, vec2(tc12.x, tc12.y)).rgb * (w12.x * w12.y)
           + texture(uHistory, vec2(tc3.x, tc12.y)).rgb * (w3.x * w12.y)
           + texture(uHistory, vec2(tc12.x, tc3.y)).rgb * (w12.x * w3.y);
    float weight = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    return toWork(max(c / weight, vec3(0.0)));
}

void main()
{
    vec3 center = current(vUV);
    if (!uValid) { FragColor = vec4(fromWork(center), 1.0); return; }

    // Where was this surface point on the previous frame? (camera motion only: moving objects are caught by the clamp)
    float depth = texture(uDepth, vUV).r;
    vec4 world = uInvViewProj * vec4(vUV * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    world /= world.w;
    vec4 now = uViewProj * world;
    vec4 before = uPrevViewProj * world;
    vec2 nowUV = now.xy / now.w * 0.5 + 0.5;
    vec2 prevUV = before.xy / before.w * 0.5 + 0.5;
    vec2 histUV = vUV + (prevUV - nowUV);

    bool inside = before.w > 0.0 && all(greaterThan(histUV, vec2(0.0))) && all(lessThan(histUV, vec2(1.0)));
    if (!inside) { FragColor = vec4(fromWork(center), 1.0); return; }

    // The colours this pixel could plausibly have: the mean and spread of its 3x3 neighbourhood
    vec3 sum = center, sum2 = center * center;
    vec3 lo = center, hi = center;
    for (int y = -1; y <= 1; ++y)
        for (int x = -1; x <= 1; ++x)
        {
            if (x == 0 && y == 0) continue;
            vec3 c = current(vUV + vec2(x, y) * uTexel);
            sum += c;
            sum2 += c * c;
            lo = min(lo, c);
            hi = max(hi, c);
        }
    vec3 mean = sum / 9.0;
    vec3 sigma = sqrt(max(sum2 / 9.0 - mean * mean, vec3(0.0)));
    vec3 boxMin = max(mean - uClip * sigma, lo);
    vec3 boxMax = min(mean + uClip * sigma, hi);

    vec3 hist = history(histUV);
    vec3 clamped = clamp(hist, boxMin, boxMax);

    // Trust the history less the more it had to be corrected (a disocclusion, a moving object) and the faster the camera moves
    float corrected = clamp(length(hist - clamped) * 4.0, 0.0, 1.0);
    float speed = length((prevUV - nowUV) / uTexel);
    float blend = mix(uBlend, 0.5, max(corrected, clamp(speed / 6.0, 0.0, 1.0) * 0.5));

    FragColor = vec4(fromWork(mix(clamped, center, blend)), 1.0);
}
