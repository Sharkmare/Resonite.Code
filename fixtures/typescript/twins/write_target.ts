const thing = object("Thing");
thing.graph("Logic", () => {
  runs(HostUser());
  let user = HostUser();
  let count = StoredValue<int>();
  when(ButtonEvents().Pressed, () => {
    user = 3;
    count = 4;
    thing = 5;
  });
});
