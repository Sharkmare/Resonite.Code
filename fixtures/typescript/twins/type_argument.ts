// A Value or Object generic given the other kind of type: the finding names the twin that takes it.
const twins = object("Twins");
twins.variable<int>("Twins/Count", 0);
twins.add(ReferenceField<int>);
twins.add(ValueField<Slot>);
twins.add(ValueField<float>);
twins.add(ReferenceField<Slot>);
twins.graph("Compare", () => {
  runs(HostUser());
  const slots = ValueEquals<Slot>({ A: twins, B: twins });
  const boxed = ObjectEquals<int>({ A: $["Twins/Count"], B: $["Twins/Count"] });
  const counts = ValueEquals<int>({ A: $["Twins/Count"], B: $["Twins/Count"] });
  when(ButtonEvents().Pressed, () => {
    If({ Condition: slots }, { OnTrue: () => { If({ Condition: boxed }, { OnTrue: () => { If({ Condition: counts }, { OnTrue: () => { $["Twins/Count"] = 1; } }); } }); } });
  });
});
