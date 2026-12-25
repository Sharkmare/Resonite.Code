box = object("Box")
box.variable[int]("Box/Count", 7)
box.variable[bool]("Box/Open", False)
with box.graph("Logic"):
    runs(HostUser())
    count = var["Box/Count"]
    is_open = var["Box/Open"]
    fine = is_open and not is_open or count > 1
    both = count and count
    either = count or count
    neither = not count
