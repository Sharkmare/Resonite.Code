gate = object("Gate")
gate.variable[bool]("Gate/Open", False)
gate.variable[int]("Gate/Count", 0)
gate.variable[string]("Gate/Label", "")
with gate.graph("Logic"):
    runs(HostUser())
    both = var["Gate/Open"] + var["Gate/Open"]
    text = var["Gate/Label"] - var["Gate/Label"]
    sum = var["Gate/Count"] + 1
    joined = var["Gate/Label"] + var["Gate/Label"]
    scaled = float3(1, 2, 3) * 2
    mixed = var["Gate/Count"] + 2.5
    with when(ButtonEvents().Pressed):
        var["Gate/Count"] = sum
