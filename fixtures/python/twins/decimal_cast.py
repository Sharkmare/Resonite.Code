money = object("Money")
with money.graph("Logic"):
    huge = 1e30
    infinite = Cast_float_To_decimal(Input=1.0 / 0.0)
    undefined_value = Cast_double_To_decimal(Input=0.0 / 0.0)
    large = Cast_double_To_decimal(Input=huge)
    negated = Cast_float_To_decimal(Input=-huge)
    fine = Cast_float_To_decimal(Input=7.5)
