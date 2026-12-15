const box = object("Box");
const index = box.add(ValueField<int>);
box.graph("Logic", () => {
  runs(HostUser());
  const out = HostUser();
  when(ButtonEvents().Pressed, () => {
    emit("as");
  });
});

function Wait(where: float, Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    emit("Done");
  });
}
