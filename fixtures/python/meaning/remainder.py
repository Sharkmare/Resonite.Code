box = object("Box")
box.variable[int]("Box/Count", 7)
with box.graph("Logic"):
    runs(HostUser())
    count = var["Box/Count"]
    signed = count % 3
    negative = 7 % -3
    constant = 7 % 3
    with when(ButtonEvents().Pressed):
        var["Box/Count"] %= 3
