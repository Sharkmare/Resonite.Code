with graph("Loose"):
    with when(ButtonEvents().Pressed):
        HostUser()
        via(If(Condition=True), "Run")
        float3(1, 2, 3)
