// LUT: colour grading with a lookup table, the way film and photo tools do it. Point Table at a .cube file (DaVinci
// Resolve, Photoshop, most grading packs) or at a strip image (256 x 16, 1024 x 32...). Add it to a scene's Volume in
// the Hierarchy. Samples: TealOrange, Vintage and Noir in Shaders/LUTs.
param lut Table = "Shaders/LUTs/TealOrange.cube"
param float Strength = 1.0 range 0 1            // 0 = the picture as it was

screen
{
    color = mix(color, applyLut(Table, color), Strength);
}
