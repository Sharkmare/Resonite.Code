box = object("Box")
box.variable[int]("Box/Count", 7)
box.variable[float]("Box/Ratio", 0)
box.variable[int2]("Box/Size")
with box.graph("Logic"):
    runs(HostUser())
    count = var["Box/Count"]
    wrong = count / 2
    literal = 7 / 2
    pair = var["Box/Size"] / var["Box/Size"]
    asked = idiv(count, 2)
    ratio = count / 2.0
    wrongly_asked = idiv(var["Box/Ratio"], 2)
    with when(ButtonEvents().Pressed):
        var["Box/Count"] /= 2
