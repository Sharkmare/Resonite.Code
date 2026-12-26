const money = object("Money");
money.graph("Logic", () => {
  const huge = 1e30;
  const infinite = Cast_float_To_decimal({ Input: 1.0 / 0.0 });
  const undefined_value = Cast_double_To_decimal({ Input: 0.0 / 0.0 });
  const large = Cast_double_To_decimal({ Input: huge });
  const negated = Cast_float_To_decimal({ Input: -huge });
  const fine = Cast_float_To_decimal({ Input: 7.5 });
});
