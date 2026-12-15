function Pulse(Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    emit("Finished");
  });
}

graph("Loose", () => {
  when(ButtonEvents().Pressed, () => {
    emit("Done");
  });
});
