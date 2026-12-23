// The basic view: one flat colour per mesh part. No textures, lights, shadows or effects. (Vertex shader: depth.vert.)
uniform vec3 uFlatColor;

out vec4 FragColor;

void main()
{
    FragColor = vec4(uFlatColor, 1.0);
}
