def Delay(seconds: float = 1, *, Trigger: impulse) -> {"Done": impulse}:
    with when(Trigger):
        with DelayUpdatesOrSecondsFloat(Duration=seconds) as _:
            with _.Next:
                emit("Done")


with graph("Loose"):
    with when(ButtonEvents().Pressed):
        with Delay(seconds=2) as wait:
            with wait.Done:
                fire(wait)
