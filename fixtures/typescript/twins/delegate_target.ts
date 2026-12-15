const panel = object("Panel");
const arrow = panel.add(ArrowMesh, {});
const lid = panel.slot("Lid");
panel.add(TouchButton, { Pressed: arrow.OnBakeMesh });
panel.add(TouchButton, { Pressed: arrow.Explode });
panel.add(TouchButton, { Pressed: lid.Destroy });
panel.add(TouchButton, { Pressed: arrow });
panel.add(TouchButton, { Pressed: arrow.BakeMesh });
