graph("Loose", () => {
  when(ButtonEvents().Pressed, () => {
    HostUser();
    via(If({ Condition: true }), "Run");
    float3(1, 2, 3);
  });
});
