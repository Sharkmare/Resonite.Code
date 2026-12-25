thing = object("Thing")
with thing.graph("Logic"):
    runs(HostUser())
    with when(ButtonEvents().Pressed):
        var["Game/Score"] = counter
        fire(nowhere)
