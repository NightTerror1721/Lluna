local __lluna_getmetatable = getmetatable local __lluna_mathtype = math.type local __lluna_next = next local __lluna_rawget = rawget local __lluna_setmetatable = setmetatable local __lluna_type = type local function __lluna_is(v, c) local m, i = __lluna_getmetatable(v), 0 while m and i < 64 do if m == c then return true end local p = __lluna_getmetatable(m) m = p and __lluna_rawget(p, "__index") i = i + 1 end return false end local __lluna_is1, __lluna_is2, __lluna_is3, __lluna_is4, __lluna_is5, __lluna_is6, __lluna_is7 __lluna_is1 = function(v, __lluna_c1) if __lluna_type(v) ~= "table" then return false end for k, e in __lluna_next, v do if __lluna_mathtype(k) ~= "integer" or k < 1 or not (__lluna_mathtype(e) == "integer") then return false end end return true end __lluna_is2 = function(v, __lluna_c1) if __lluna_type(v) ~= "table" then return false end for k, e in __lluna_next, v do if not (__lluna_type(k) == "string") or not (__lluna_type(e) == "boolean") then return false end end return true end __lluna_is3 = function(v, __lluna_c1) if __lluna_type(v) ~= "table" then return false end local n = #v if n < 2 or n > 2 then return false end return (__lluna_type(v[1]) == "string") and (__lluna_mathtype(v[2]) == "integer") end __lluna_is4 = function(v, __lluna_c1) return __lluna_type(v) == "table" and __lluna_is5(v.children, __lluna_c1) and (__lluna_mathtype(v.value) == "integer") end __lluna_is5 = function(v, __lluna_c1) if __lluna_type(v) ~= "table" then return false end for k, e in __lluna_next, v do if __lluna_mathtype(k) ~= "integer" or k < 1 or not __lluna_is4(e, __lluna_c1) then return false end end return true end __lluna_is6 = function(v, __lluna_c1) return __lluna_type(v) == "table" and (__lluna_mathtype(v.hp) == "integer") end __lluna_is7 = function(v, __lluna_c1) if __lluna_type(v) ~= "table" then return false end for k, e in __lluna_next, v do if __lluna_mathtype(k) ~= "integer" or k < 1 or not __lluna_is(e, __lluna_c1) then return false end end return true end -- v0.9 (plan §12.4–§12.6): match, parameter defaults, continue, compound assignment, universal 'is'






                                           
                                              
                            
                                                

local Unit = {} Unit.__index = Unit;
  
  function Unit.__init(self, hp              ); if hp == nil then hp = 10 end
    self.hp = hp
  end function Unit.new(...) local self = __lluna_setmetatable({}, Unit) Unit.__init(self, ...) return self end
  function Unit:hit(by             ) if by == nil then by = 1 end
    self.hp = self.hp - (by)
    return self.hp
  end
  function Unit:label() return "unit " .. self.hp end
;

local Hut = {} Hut.__index = Hut;
  
function Hut.__init(self) self.size = 1 end function Hut.new(...) local self = __lluna_setmetatable({}, Hut) Hut.__init(self, ...) return self end

local function describe(o       )        
  
    if o == 1 or o == 2 then return "work"
    elseif o == 3 then return "war"
  end
end

local function what(x                     )        
  
    if __lluna_is(x, Unit) then return x:label()
    elseif __lluna_is(x, Hut) then return "hut " .. x.size
    elseif (__lluna_type(x) == "string") then return "text " .. x
  end
end

local function area(s       )        
  do local __lluna_m = s.kind
    if __lluna_m == "circle" then return s.r * s.r * 3
    elseif __lluna_m == "square" then return s.side * s.side
  end end
end

local function sum(t      )         
  local total = t.value
  for _, c in ipairs(t.children) do total = total + (sum(c)) end
  return total
end

local function kinds(v     )        
  local out           = {}
  if __lluna_is1(v, Unit) then out[#out + 1] = "ints" end
  if __lluna_is2(v, Unit) then out[#out + 1] = "flags" end
  if __lluna_is3(v, Unit) then out[#out + 1] = "pair" end
  if __lluna_is4(v, Unit) then out[#out + 1] = "tree " .. sum(v) end
  if __lluna_is6(v, Unit) then out[#out + 1] = "has hp" end
  if __lluna_is7(v, Unit) then out[#out + 1] = "units" end
  return table.concat(out, ",")
end

local function join(items          , sep       , last               )         if sep == nil then sep = ", " end if last == nil then last = nil end
  local s = ""
  for i, it in ipairs(items) do
    if it == "" then goto __continue1 end
    if s ~= "" then s = s .. ((i == #items and last or sep)) end
    s = s .. (it)
  ::__continue1:: end
  return s
end

local u = Unit.new()
local hits = 0
repeat do
  hits = hits + (1)
  if hits % 2 == 0 then goto __continue2 end
  u:hit(3) ::__continue2:: end
until hits >= 4
print(describe(2), describe(3), what(u), what(Hut.new()), what("x"))
print(area({ kind = "circle", r = 1 }), area({ kind = "square", side = 2 }), u.hp, u:hit())
print(kinds({ 1, 2 }), kinds({ a = true }), kinds({ "a", 1 }), kinds({ value = 1, children = { { value = 2, children = {} } } }))
print(kinds(u), kinds({ Unit.new(1) }), kinds(5))
print(join({ "a", "", "b", "c" }), join({ "a", "b" }, "-"), join({ "a", "b", "c" }, ", ", " and "))
