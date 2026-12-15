const thing = object("Thing");
thing.add(BoxCollider, { Size: float2(1, 1) });
thing.add(BoxCollider, { Type: Solid });
thing.add(ValueField<byte>, { Value: 300 });
thing.add(PBS_Metallic, { AlbedoColor: colorX(1, 1, 1, 1) });
