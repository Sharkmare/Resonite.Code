// A door that slides open when its button is pressed.
const door = object("Sliding Door");
door.space("Door");
const is_open = door.variable<bool>("Door/IsOpen", false);

const panel = door.slot("Panel");
const panel_mesh = panel.add(BoxMesh, { Size: float3(1, 2, 0.05) });
const panel_material = panel.add(PBS_Metallic, { AlbedoColor: colorX(0.2, 0.5, 0.8, 1, sRGB) });
panel.add(MeshRenderer, { Mesh: panel_mesh, Materials: [panel_material] });
panel.add(BoxCollider, { Size: float3(1, 2, 0.05) });

const button = door.slot("Toggle Button", { Position: float3(0.8, 1.2, 0) });
button.add(BoxCollider, { Size: float3(0.1, 0.1, 0.05) });
const press = button.add(TouchButton);

door.slot("Logic").graph("Door Logic", () => {
  runs(HostUser());

  when(ButtonEvents({ Button: press }).Pressed, () => {
    $["Door/IsOpen"] = !$["Door/IsOpen"];
  });

  drive(panel.Position, ValueSmoothLerp<float3>({
    Input: $["Door/IsOpen"] ? float3(-1.05, 1, 0) : float3(0, 1, 0),
    Speed: 6,
  }));
});
