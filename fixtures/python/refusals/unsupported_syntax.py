class Door:
    pass


box = object("Box")
with box.graph("Logic"):
    runs(HostUser())
    power = 2 ** 8
    share = 7 // 2
    between = 0 < power < 10
    label = f"count {power}"
    values = [item for item in range(3)]
    half = values[1:2]
    with when(ButtonEvents().Pressed):
        for i in range(1, 3):
            StartAsyncTask()
        for i in range(0, 9, 2):
            StartAsyncTask()
        for i in range(3):
            StartAsyncTask()
        else:
            StartAsyncTask()
        first, second = 1, 2
        power += 1 if power in values else 0
        print(*values)
