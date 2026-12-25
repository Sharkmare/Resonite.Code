def Pulse(Trigger: impulse) -> {"Done": impulse}:
    with when(Trigger):
        emit("Finished")


with graph("Loose"):
    with when(ButtonEvents().Pressed):
        emit("Done")
