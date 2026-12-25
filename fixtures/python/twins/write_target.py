thing = object("Thing")
with thing.graph("Logic"):
    runs(HostUser())
    user = HostUser()
    count = StoredValue[int]()
    with when(ButtonEvents().Pressed):
        user = 3
        count = 4
        thing = 5
