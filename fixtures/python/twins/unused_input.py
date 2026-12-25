with graph("Loose"):
    target = input[Slot]()
    other = input[Slot]()
    runs(HostUser())
    drive(target.Position, float3(0, 0, 0))
