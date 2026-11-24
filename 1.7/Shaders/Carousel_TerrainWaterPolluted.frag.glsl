#version 450

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUvObj;  // object-space XZ
layout(location = 2) in vec4 vClip;   // clip-space position

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _Color;                          // @color @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _WaterCastVectSun;               // global, set by SkyManager
    vec4 _WaterCastVectMoon;              // global, set by SkyManager
    vec4 _MainCameraScreenParams;         // global, set by WaterInfo.SetTextures
    vec4 _BurnColor;                      // @color @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec4 _BurnScale;                      // @default = vec4(1.0, 1.0, 1.0, 1.0)
    vec2 _MapSize;
    vec2 _ScrollSpeed;                    // @default = vec2(0.0, 0.0)
    float _DayPercent;                    // global, set by SkyManager
    float _GameSeconds;                   // global, set by TickManager
    float _LightsourceShineSizeReduction; // global, set by SkyManager, an authored default would shadow it
    float _LightsourceShineIntensity;     // global, set by SkyManager
} u;

layout(set = 2, binding = 1) uniform sampler2D _MainTex;            // water lighting ramp (diffuse x specular)
layout(set = 2, binding = 2) uniform sampler2D _AlphaAddTex;        // noise for the rough terrain-edge fade
layout(set = 2, binding = 3) uniform sampler2D _WaterOutputTex;     // global: ripple height field (screen space)
layout(set = 2, binding = 4) uniform sampler2D _WaterReflectionTex; // global: cloud reflection
layout(set = 2, binding = 5) uniform sampler2D _NoiseTex;           // global: surface noise
layout(set = 2, binding = 6) uniform sampler2D _BurnTex;            // pollution burn overlay

vec2 flipV(vec2 uv) { return vec2(uv.x, 1.0 - uv.y); } 

const float WaterRippleIntensity = 0.002;
const float WaterDiffuseExaggerationNeg = 100.0;
const float WaterDiffuseExaggerationPos = 5.0;
const float PretendFov = 0.2;
const float SunDistanceReduction = 50.0;
const float ParallaxFactor = 0.2;
const float ReflectionIntensityDay = 0.04;
const float ReflectionIntensityNight = 0.06;
const float ReflectionDistance = 10.0;
const float ReflectionScale = 3.0;
const float ReflectionSpeed = 0.003;

float waterDiffuseIntensity(vec3 normal, vec3 lightDirection)
{
    float current = dot(-lightDirection, normal);
    float vertical = dot(-lightDirection, vec3(0.0, 0.0, 1.0));
    if (current < vertical)
        return pow(current / vertical, WaterDiffuseExaggerationNeg) * 0.5;
    return (1.0 - pow(1.0 - (current - vertical) / (1.0 - vertical), WaterDiffuseExaggerationPos)) * 0.5 + 0.5;
}

float waterSpecularIntensity(vec3 normal, vec3 lightDirection, vec3 viewDirection)
{
    return pow(max(0.0, dot(reflect(-lightDirection, normal), viewDirection)), u._LightsourceShineSizeReduction) * u._LightsourceShineIntensity;
}

vec3 calculateViewDirection(vec2 pos)
{
    float fovPerPixel = PretendFov / max(u._MainCameraScreenParams.x, u._MainCameraScreenParams.y);
    return normalize(vec3(pos.x * u._MainCameraScreenParams.x * -fovPerPixel, pos.y * u._MainCameraScreenParams.y * -fovPerPixel, -1.0));
}

vec4 calculateWaterColor(float diffuse, float specular)
{
    return texture(_MainTex, vec2(diffuse, 1.0 - specular));
}

float roughFade(vec2 position, float rawAlpha)
{
    const float noiseImportance = 0.6;
    const float exPart = 1.0 - noiseImportance;
    float noise = texture(_AlphaAddTex, flipV(position * 2.0)).r * 0.333
                + texture(_AlphaAddTex, flipV(position * 5.0)).g * 0.333
                + texture(_AlphaAddTex, flipV(position * 10.0)).b * 0.333;
    float alpha = mix(rawAlpha, noise, noiseImportance);
    alpha -= (1.0 - exPart) * 0.5;
    alpha /= exPart;
    const float clampSpeed = 1.5;
    alpha = clamp(alpha, max(rawAlpha * clampSpeed - clampSpeed + 1.0, 0.0), min(rawAlpha * clampSpeed, 1.0));
    return alpha;
}

vec3 softLight(vec3 base, vec3 blend)
{
    vec3 limit = step(vec3(0.5), blend);
    return mix(2.0 * base * blend + base * base * (1.0 - 2.0 * blend),
               sqrt(max(base, vec3(0.0))) * (2.0 * blend - 1.0) + (2.0 * base) * (1.0 - blend),
               limit);
}

void main()
{
    vec2 screenBase = (vClip.xy / vClip.w) * 0.5 + 0.5;  // vulkan y down like the ripple target it samples
    vec2 postex = vec2(vClip.x, -vClip.y) / vClip.w;      // unity's clip y is up, the view and parallax maths assume it
    vec2 uv = vUvObj / 16.0;

    vec3 viewDirection = calculateViewDirection(postex);

    vec2 texelSize = 1.0 / vec2(textureSize(_WaterOutputTex, 0));
    float heighttl = texture(_WaterOutputTex, vec2(screenBase.x - texelSize.x * 0.5, screenBase.y - texelSize.y * 0.5)).r - 0.5;
    float heighttr = texture(_WaterOutputTex, vec2(screenBase.x + texelSize.x * 0.5, screenBase.y - texelSize.y * 0.5)).r - 0.5;
    float heightbl = texture(_WaterOutputTex, vec2(screenBase.x - texelSize.x * 0.5, screenBase.y + texelSize.y * 0.5)).r - 0.5;
    float heightbr = texture(_WaterOutputTex, vec2(screenBase.x + texelSize.x * 0.5, screenBase.y + texelSize.y * 0.5)).r - 0.5;

    float hdx = (heighttr + heightbr) - (heighttl + heightbl);
    float hdy = (heightbl + heightbr) - (heighttl + heighttr);

    // Use the full UV Jacobian. Its length stays constant as the map camera turns.
    vec2 uvDx = dFdx(uv);
    vec2 uvDy = dFdy(uv);
    vec2 uvPixelSize = sqrt(vec2(dot(uvDx, uvDx), dot(uvDy, uvDy)));
    float dist = length(uvPixelSize);
    float colorA = max(vColor.a, 1e-4);
    vec3 normal = normalize(vec3(hdx, hdy, dist / colorA / WaterRippleIntensity));

    // The height gradient is in screen coordinates (Vulkan Y down). Undo the
    // zero-yaw Y convention, then project each light into this camera's basis.
    vec2 screenRight = uvDx / max(uvPixelSize.x, 1e-8);
    vec2 screenDown = uvDy / max(uvPixelSize.y, 1e-8);
    vec2 worldSun = u._WaterCastVectSun.xz * vec2(1.0, -1.0);
    vec2 screenSun = vec2(dot(worldSun, screenRight), dot(worldSun, screenDown));
    vec3 castVectorSun = normalize(vec3(-screenSun, -SunDistanceReduction));
    float specularIntensitySun = waterSpecularIntensity(normal, castVectorSun, viewDirection);
    float diffuseIntensitySun = waterDiffuseIntensity(normal, castVectorSun);

    vec2 worldMoon = u._WaterCastVectMoon.xz * vec2(1.0, -1.0);
    vec2 screenMoon = vec2(dot(worldMoon, screenRight), dot(worldMoon, screenDown));
    vec3 castVectorMoon = normalize(vec3(-screenMoon, -SunDistanceReduction));
    float specularIntensityMoon = waterSpecularIntensity(normal, castVectorMoon, viewDirection);
    float diffuseIntensityMoon = waterDiffuseIntensity(normal, castVectorMoon);

    float moonW = u._WaterCastVectMoon.w;
    float sunW = u._WaterCastVectSun.w;
    float lightDenom = max(moonW + sunW, 1e-4);
    vec4 litCol = mix(calculateWaterColor(diffuseIntensitySun, specularIntensitySun),
                      calculateWaterColor(diffuseIntensityMoon, specularIntensityMoon),
                      moonW / lightDenom);
    float sunAmount = length(vec2(moonW, sunW));
    vec4 finalCol = mix(calculateWaterColor(0.0, 0.0), litCol, sunAmount) * vColor;

    float adjustedDay = 2.0 * mix(u._DayPercent, 1.0 - u._DayPercent, step(u._DayPercent, 0.5));
    vec2 aspect2 = vec2(1.0, u._MainCameraScreenParams.y / u._MainCameraScreenParams.x);
    float reflectionIntensity = mix(ReflectionIntensityNight, ReflectionIntensityDay, adjustedDay);
    vec2 reflectionUV = (mix(uv / 16.0, postex * aspect2 * 0.5 + 0.5, ParallaxFactor) + u._GameSeconds * ReflectionSpeed) * ReflectionScale + normal.xz * ReflectionDistance;
    finalCol.rgb += (1.0 - 2.0 * texture(_WaterReflectionTex, flipV(reflectionUV)).rgb) * reflectionIntensity;

    finalCol.a = roughFade(uv, finalCol.a);
    finalCol.xyz = mix(finalCol.xyz, finalCol.xyz + texture(_NoiseTex, flipV(uv)).xyz - vec3(0.5), 0.025);

    // Pollution overlay.
    vec4 burnTex = texture(_BurnTex, flipV(uv * u._BurnScale.xy + u._GameSeconds * u._ScrollSpeed));
    burnTex.rgb = mix(burnTex.rgb, vec3(0.5), 1.0 - burnTex.a * u._BurnColor.a);
    finalCol.rgb = softLight(finalCol.rgb, burnTex.rgb);

    outColor = finalCol * u._Color;
}
