local __lluna_getmetatable = getmetatable local __lluna_rawget = rawget local __lluna_rawset = rawset local __lluna_setmetatable = setmetatable local __lluna_type = type local function __lluna_is(v, c) local m, i = __lluna_getmetatable(v), 0 while m and i < 64 do if m == c then return true end local p = __lluna_getmetatable(m) m = p and __lluna_rawget(p, "__index") i = i + 1 end return false end -- L4 golden: classes lower to the hand-written Lua idiom on the same lines.
               
               
                 
   

local Unit = {} Unit.__index = Unit Unit.__get = {} Unit.__set = {} Unit.__index = function(t, k) local g = Unit.__get[k] if g ~= nil then return g(t) end return Unit[k] end Unit.__newindex = function(t, k, v) local s = Unit.__set[k] if s ~= nil then s(t, v) else __lluna_rawset(t, k, v) end end;
  
  
  
  Unit.nextId = 1;

  function Unit.__init(self, hp         ) self.label = "unit";
    self.hp = hp
    self.id = Unit.nextId
    Unit.nextId = Unit.nextId + 1
  end function Unit.new(...) local self = __lluna_setmetatable({}, Unit) Unit.__init(self, ...) return self end

  

  function Unit:greet()        
    return self.label .. "#" .. self.id .. " hp=" .. self.hp
  end

  Unit.__get.alive = function(self)         
    return self.hp > 0
  end

  function Unit:hit(damage         )
    self.hp = math.max(0, self.hp - damage)
  end
;

local Brave = __lluna_setmetatable({}, { __index = Unit }) Brave.__index = Brave Brave.__get = __lluna_setmetatable({}, { __index = Unit.__get }) Brave.__set = __lluna_setmetatable({}, { __index = Unit.__set }) Brave.__index = function(t, k) local g = Brave.__get[k] if g ~= nil then return g(t) end return Brave[k] end Brave.__newindex = function(t, k, v) local s = Brave.__set[k] if s ~= nil then s(t, v) else __lluna_rawset(t, k, v) end end;
  function Brave.__init(self);
    Unit.__init(self, 10);
    self.label = "brave"
  end function Brave.new(...) local self = __lluna_setmetatable({}, Brave) Brave.__init(self, ...) return self end

  function Brave:power()         
    return 1
  end
;

local Warrior = __lluna_setmetatable({}, { __index = Unit }) Warrior.__index = Warrior Warrior.__get = __lluna_setmetatable({}, { __index = Unit.__get }) Warrior.__set = __lluna_setmetatable({}, { __index = Unit.__set }) Warrior.__index = function(t, k) local g = Warrior.__get[k] if g ~= nil then return g(t) end return Warrior[k] end Warrior.__newindex = function(t, k, v) local s = Warrior.__set[k] if s ~= nil then s(t, v) else __lluna_rawset(t, k, v) end end;
  

  function Warrior.__init(self, rage         );
    Unit.__init(self, 30) self.rage = 0;
    self.label = "warrior"
    self.rage = rage
  end function Warrior.new(...) local self = __lluna_setmetatable({}, Warrior) Warrior.__init(self, ...) return self end

  function Warrior:power()         
    return 5 + self.rage
  end

  function Warrior:greet()        
    return Unit.greet(self) .. " rage=" .. self.rage
  end

  function Warrior:hit(damage         )
    Unit.hit(self, damage // 2)
  end
;

local Squad = {} Squad.__index = Squad;
  

  function Squad:add(u   )          
    table.insert(self.members, u)
    return self
  end

  function Squad:total()         
    local sum = 0
    for _, u in ipairs(self.members) do
      if u.alive then sum = sum + u:power() end
    end
    return sum
  end

  function Squad:__len()         
    return #self.members
  end

  function Squad:__lt(other          )         
    return self:total() < other:total()
  end
function Squad.__init(self) self.members = {} end function Squad.new(...) local self = __lluna_setmetatable({}, Squad) Squad.__init(self, ...) return self end

local Point = {} Point.__index = Point;
  
  

  function Point.at(x        , z        )       
    local p = Point.new()
    p.x = x
    p.z = z
    return p
  end

  function Point:__add(o       )       
    return Point.at(self.x + o.x, self.z + o.z)
  end

  function Point:__eq(o       )         
    return self.x == o.x and self.z == o.z
  end

  function Point:__tostring()        
    return "(" .. self.x .. ", " .. self.z .. ")"
  end
function Point.__init(self) self.x = 0 self.z = 0 end function Point.new(...) local self = __lluna_setmetatable({}, Point) Point.__init(self, ...) return self end

local w = Warrior.new(2)
local squad = Squad.new        ():add(Brave.new()):add(w)
w:hit(10)
local named        = w
print(named:greet(), w.alive, #squad, squad:total())
print(squad < Squad.new        ():add(Warrior.new(9)))
print(tostring(Point.at(1, 2) + Point.at(3, 4)), Point.at(1, 1) == Point.at(1, 1))

local function describe(u                     )        
  if __lluna_is(u, Warrior) then
    return "warrior with rage " .. u.rage
  elseif __lluna_is(u, Unit) then
    return "unit " .. u.label
  elseif (__lluna_type(u) == "string") then
    return "name " .. u
  end
  return "nothing"
end
print(describe(w), describe(Brave.new()), describe("x"), describe(nil))
