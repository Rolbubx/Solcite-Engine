in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;
uniform vec2 uTexel;
uniform float uSubpixel;    // 0..1: how much thin features / isolated pixels are blurred
uniform float uEdgeThreshold;     // minimum contrast to treat as an edge
uniform float uEdgeThresholdMin;  // ignore edges in very dark areas

// FXAA 3.11 (quality, simplified): finds the edge direction, walks along it to its ends and blends across it.
float luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

vec3 fetch(vec2 uv) { return texture(uInput, uv).rgb; }

void main()
{
    vec3 cM = fetch(vUV);
    float lM = luma(cM);
    float lN = luma(fetch(vUV + vec2(0, -1) * uTexel));
    float lS = luma(fetch(vUV + vec2(0,  1) * uTexel));
    float lW = luma(fetch(vUV + vec2(-1, 0) * uTexel));
    float lE = luma(fetch(vUV + vec2( 1, 0) * uTexel));

    float lMin = min(lM, min(min(lN, lS), min(lW, lE)));
    float lMax = max(lM, max(max(lN, lS), max(lW, lE)));
    float range = lMax - lMin;
    if (range < max(uEdgeThresholdMin, lMax * uEdgeThreshold))
    {
        FragColor = vec4(cM, 1.0);
        return;
    }

    float lNW = luma(fetch(vUV + vec2(-1, -1) * uTexel));
    float lNE = luma(fetch(vUV + vec2( 1, -1) * uTexel));
    float lSW = luma(fetch(vUV + vec2(-1,  1) * uTexel));
    float lSE = luma(fetch(vUV + vec2( 1,  1) * uTexel));

    // Sub-pixel aliasing: how far the centre is from the average of its neighbours
    float lAvg = (lN + lS + lW + lE) * 0.25;
    float subpix = clamp(abs(lAvg - lM) / range, 0.0, 1.0);
    subpix = smoothstep(0.0, 1.0, subpix);
    subpix = subpix * subpix * uSubpixel;

    // Horizontal or vertical edge?
    float edgeH = abs((lNW + lSW) - 2.0 * lW) + abs((lN + lS) - 2.0 * lM) * 2.0 + abs((lNE + lSE) - 2.0 * lE);
    float edgeV = abs((lNW + lNE) - 2.0 * lN) + abs((lW + lE) - 2.0 * lM) * 2.0 + abs((lSW + lSE) - 2.0 * lS);
    bool horizontal = edgeH >= edgeV;

    // The side of the pixel with the steepest gradient is the edge
    float l1 = horizontal ? lN : lW;
    float l2 = horizontal ? lS : lE;
    float g1 = abs(l1 - lM);
    float g2 = abs(l2 - lM);
    bool first = g1 >= g2;
    float gradient = max(g1, g2) * 0.25;
    float lEdge = 0.5 * ((first ? l1 : l2) + lM);

    vec2 stepDir = horizontal ? vec2(0.0, uTexel.y) : vec2(uTexel.x, 0.0);
    if (first) stepDir = -stepDir;
    vec2 along = horizontal ? vec2(uTexel.x, 0.0) : vec2(0.0, uTexel.y);

    // Walk both ways along the edge until its luma stops matching (or 12 steps)
    vec2 uv = vUV + stepDir * 0.5;
    vec2 uvP = uv + along;
    vec2 uvN = uv - along;
    float dP = luma(fetch(uvP)) - lEdge;
    float dN = luma(fetch(uvN)) - lEdge;
    bool doneP = abs(dP) >= gradient;
    bool doneN = abs(dN) >= gradient;
    for (int i = 0; i < 12 && !(doneP && doneN); ++i)
    {
        if (!doneP) { uvP += along; dP = luma(fetch(uvP)) - lEdge; doneP = abs(dP) >= gradient; }
        if (!doneN) { uvN -= along; dN = luma(fetch(uvN)) - lEdge; doneN = abs(dN) >= gradient; }
    }

    float distP = horizontal ? (uvP.x - vUV.x) : (uvP.y - vUV.y);
    float distN = horizontal ? (vUV.x - uvN.x) : (vUV.y - uvN.y);
    bool closerP = distP < distN;
    float dist = min(distP, distN);
    float length = distP + distN;

    // Only blend if the end of the edge is on the side that agrees with the centre pixel
    bool centreSmaller = lM < lEdge;
    bool endOk = ((closerP ? dP : dN) < 0.0) != centreSmaller;
    float edgeBlend = endOk ? (0.5 - dist / length) : 0.0;

    float blend = max(edgeBlend, subpix);
    FragColor = vec4(fetch(vUV + stepDir * blend), 1.0);
}
