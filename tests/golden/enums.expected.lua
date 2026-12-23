local __lluna_setmetatable = setmetatable -- L4 golden: enum members are inlined; the table exists only when the enum is a value.




local Mode = __lluna_setmetatable({ Attack = "attack", Defend = "defend" }, { __index = { values = function() return { "attack", "defend" } end, name = function(_, v) return ({ [ "attack" ] = "Attack", [ "defend" ] = "Defend" })[v] end } });












local function label(s        )        
  if s == 1 then
    return "hold"
  elseif s == 2 then
    return "guard"
  elseif s == 3 then
    return "attack"
  else
    
  end
  return "?"
end

local t         = 1 | 2
local canFly          = t & 2 ~= 0
local m       = "defend"
print(label(2), m, t, canFly, (-1), 1)
print(({ [ 1 ] = "Hold", [ 2 ] = "Guard", [ 3 ] = "Aggressive" })[3], #({ 1, 2, 3 }))

local all = Mode
for _, v in ipairs(all:values()) do
  print(v, all:name(v))
end
