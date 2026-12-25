door = object("Sliding Door")
door.space("Door")
is_open = door.variable[bool]("Door/IsOpen", False)

panel = door.slot("Panel")
panel_mesh = panel.add(BoxMesh, Size=float3(1, 2, 0.05))
panel_material = panel.add(PBS_Metallic, AlbedoColor=colorX(0.2, 0.5, 0.8, 1, sRGB))
panel.add(MeshRenderer, Mesh=panel_mesh, Materials=[panel_material])
panel.add(BoxCollider, Size=float3(1, 2, 0.05))

button = door.slot("Toggle Button", Position=float3(0.8, 1.2, 0))
button.add(BoxCollider, Size=float3(0.1, 0.1, 0.05))
press = button.add(TouchButton)

with door.slot("Logic").graph("Door Logic"):
    runs(HostUser())

    with when(ButtonEvents(Button=press).Pressed):
        var["Door/IsOpen"] = not var["Door/IsOpen"]

    drive(panel.Position, ValueSmoothLerp[float3](
        Input=float3(-1.05, 1, 0) if var["Door/IsOpen"] else float3(0, 1, 0),
        Speed=6,
    ))
