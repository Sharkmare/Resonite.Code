lamp = object("Lamp")
lamp.variable[bool]("Lamp/On", False)
lamp.variable[float]("Lamp/Level", 0)
with lamp.graph("Logic"):
    runs(HostUser())
    smooth = ValueSmoothLerp[float3](Input=var["Lamp/On"], Speed=var["Lamp/Level"])
    rounded = Round_Float(N=var["Lamp/On"])
    fine = Round_Float(N=var["Lamp/Level"])
    with when(ButtonEvents().Pressed):
        with If(Condition=rounded) as _:
            with _.OnTrue:
                var["Lamp/Level"] = fine
