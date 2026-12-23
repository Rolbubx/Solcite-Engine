in vec2 vUV;
out vec4 FragColor;

uniform sampler2D uInput;

void main()
{
    FragColor = vec4(texture(uInput, vUV).rgb, 1.0);
}
