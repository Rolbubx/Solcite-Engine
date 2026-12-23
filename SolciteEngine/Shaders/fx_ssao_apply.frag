in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;   // the scene
uniform sampler2D uAo;      // the blurred occlusion

void main()
{
    FragColor = vec4(texture(uInput, vUV).rgb * texture(uAo, vUV).r, 1.0);
}
