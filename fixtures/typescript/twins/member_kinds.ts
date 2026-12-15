const rig = object("Rig");
const hips = rig.slot("Hips");
rig.add(BipedRig, { Bones: new Map([[Hips, hips], [Elbow, hips]]) });
rig.add(BipedRig, { Bones: [hips] });
rig.add(DynamicTypeVariable, { Value: typeof Nothing });
rig.add(DynamicTypeVariable, { Value: float3(0, 0, 0) });
rig.add(ValueGradientDriver<float>, {
  Points: [
    { Position: 0, Value: 1 },
    { Place: 1, Value: 2 },
  ],
});
rig.add(ValueGradientDriver<float>, { Points: { Position: 0 } });
rig.add(BoxArrayMesh, { Points: [float3(0, 0, 0), 4] });
rig.add(AlphaOverLifetimeLinearGradient, { AlphaOverLifetime: [key(0, 1), key(1)] });
