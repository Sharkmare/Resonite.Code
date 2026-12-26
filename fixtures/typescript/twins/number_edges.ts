const thing = object("Thing", {
  Position: float3(-0.0, 16777216, 3.4028235e38),
  OrderOffset: -9223372036854775808,
});
thing.variable<int>("Thing/Small", -2147483648);
thing.variable<long>("Thing/Large", 9223372036854775807);
thing.variable<ulong>("Thing/Unsigned", 0xFFFF_FFFF_FFFF_FFFF);
thing.variable<double>("Thing/Zero", -0.0);
thing.variable<double>("Thing/Exact", 9007199254740992);
thing.graph("Logic", () => {
  const past_int = 5000000000;
  const past_float = 1e39;
  runs(HostUser());
  when(ButtonEvents().Pressed, () => {
    $["Thing/Large"] = past_int;
    $["Thing/Zero"] = past_float;
  });
});
