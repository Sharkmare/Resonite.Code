function Delay(seconds: float = 1, Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    DelayUpdatesOrSecondsFloat({ Duration: seconds }, {
      Next: () => { emit("Done"); },
    });
  });
}

graph("Loose", () => {
  when(ButtonEvents().Pressed, () => {
    const wait = Delay({ seconds: 2 }, {
      Done: () => { fire(wait); },
    });
  });
});
