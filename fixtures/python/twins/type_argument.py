# A Value or Object generic given the other kind of type: the finding names the twin that takes it.
twins = object("Twins")
twins.variable[int]("Twins/Count", 0)
twins.add(ReferenceField[int])
twins.add(ValueField[Slot])
twins.add(ValueField[float])
twins.add(ReferenceField[Slot])
with twins.graph("Compare"):
    runs(HostUser())
    slots = ValueEquals[Slot](A=twins, B=twins)
    boxed = ObjectEquals[int](A=var["Twins/Count"], B=var["Twins/Count"])
    counts = ValueEquals[int](A=var["Twins/Count"], B=var["Twins/Count"])
    with when(ButtonEvents().Pressed):
        with If(Condition=slots) as _:
            with _.OnTrue:
                with If(Condition=boxed) as _:
                    with _.OnTrue:
                        with If(Condition=counts) as _:
                            with _.OnTrue:
                                var["Twins/Count"] = 1
