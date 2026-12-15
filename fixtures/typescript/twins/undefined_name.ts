const thing = object("Thing");
thing.graph("Logic", () => {
  runs(HostUser());
  when(ButtonEvents().Pressed, () => {
    $["Game/Score"] = counter;
    fire(nowhere);
  });
});
