counter = object("Counter")
counter.variable[int]("Counter/Count", 0)
counter.variable[float]("Counter/Ratio", 0)
counter.variable[string]("Counter/Name", "")
display = counter.slot("Display")
with counter.graph("Logic"):
    runs(HostUser())
    stored = StoredValue[bool]()
    with when(ButtonEvents().Pressed):
        var["Counter/Count"] = var["Counter/Ratio"]
        var["Counter/Ratio"] = var["Counter/Count"]
        stored = var["Counter/Name"]
        display.Active = var["Counter/Count"]
    drive(display.Position, var["Counter/Ratio"])
