graph("Loose", () => {
  const target = input<Slot>();
  const other = input<Slot>();
  runs(HostUser());
  drive(target.Position, float3(0, 0, 0));
});
