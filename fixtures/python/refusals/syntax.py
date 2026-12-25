box = object("Box")
with box.graph("Logic"):
  runs(HostUser())
   drive(box.Position, float3(0, 0, 0))
