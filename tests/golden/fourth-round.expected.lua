local __lluna_getmetatable = getmetatable local __lluna_mathtype = math.type local __lluna_rawget = rawget local __lluna_setmetatable = setmetatable local __lluna_type = type local function __lluna_is(v, c) local m, i = __lluna_getmetatable(v), 0 while m and i < 64 do if m == c then return true end local p = __lluna_getmetatable(m) m = p and __lluna_rawget(p, "__index") i = i + 1 end return false end local function __lluna_inrange(v, lo, hi, k) if k then if __lluna_mathtype(v) ~= k then return false end elseif __lluna_type(v) ~= "number" then return false end return v >= lo and v <= hi end -- v0.10 (plan §12.6): ?. ?: ??, (x) => e, @record, `text{e}`, local { a, b } = t, reserved words as fields, ranges
                                   
                                    

                                   
                                                                               

local function owner(u       )        
  return ((u and u.owner and u.owner.name) or "nobody")
end

local function px(u      )        
  return ((u.pos and u.pos.x) or -1)
end

local a       = { name = "a", pos = { x = 3, y = 4 }, owner = { name = "red" }, hp = 7 }
local b       = { name = "b" }
print(owner(a), owner(b), owner(nil), px(a), px(b))

local list                                                = { add = function(_, n) return n + 1 end }
local none      = nil
print((list and list:add(1)), (none and none.x))

local dflt = 0
local function count()          dflt = dflt + (1) return dflt end
local hp           = nil
print((hp or count()), (a.hp or count()), dflt)

local double = function(x        )         return x * 2 end
local add = function(x         , y         ) return x + y end
local items = { 3, 1, 2 }
table.sort(items, function(p, q) return p > q end)
print(double(4), add(2, 3), table.concat(items, ","))

local Point = {} Point.__index = Point;

  
  
  
function Point.__init(self, __lluna_t) if __lluna_t == nil then __lluna_t = {} end self.x = __lluna_t.x if __lluna_t.y == nil then self.y = 0 else self.y = __lluna_t.y end self.label = __lluna_t.label end function Point.new(...) local self = __lluna_setmetatable({}, Point) Point.__init(self, ...) return self end

local Point3 = __lluna_setmetatable({}, { __index = Point }) Point3.__index = Point3;

  
function Point3.__init(self, __lluna_t) if __lluna_t == nil then __lluna_t = {} end Point.__init(self, __lluna_t) if __lluna_t.z == nil then self.z = 0 else self.z = __lluna_t.z end end function Point3.new(...) local self = __lluna_setmetatable({}, Point3) Point3.__init(self, ...) return self end

local p = Point.new({ x = 1 })
local q = Point3.new({ x = 1, y = 2, z = 3, label = "q" })
print(p.x, p.y, p.label, q.x, q.y, q.z, q.label, __lluna_is(q, Point))

local name = "Ikani"
local n = 3
print(("tribe " .. (name) .. " has " .. (n) .. " huts, " .. (n * 2) .. " braves"))
print(("braces {ok} and " .. (("nested " .. (n)))))
print(("multi\
line " .. (name)))

local x, y = (a.pos ).x, (a.pos).y
local name, hp = a.name, a.hp
print(x, y, name, hp)

local t = { ["end"] = 1, ["then"] = 2, ["repeat"] = 3 }
t["until"] = 4
print(t["end"], t["then"], t["repeat"], t["until"])

local s        = 200
local function level(k       )         return ("level " .. (k)) end
local roll          = 300
print(level(s), level(17), s + 100, __lluna_inrange(roll, 0, 255, "integer"), __lluna_inrange(12, 0, 255, "integer"))
local tt       = -12.5
print(tt, __lluna_inrange(tt, -40, 50.5, nil))
