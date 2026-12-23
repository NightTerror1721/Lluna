local __lluna_setmetatable = setmetatable --!strict
-- L8: void, inferred recursion, self, utility types, linked results, units (checked clean; output runs in Lua 5.5)
                             
                             

local function log(msg        )      
  print("log: " .. msg)
end

local function fact(n         )
  if n <= 1 then return 1 end
  return n * fact(n - 1)
end

local Pool = {} Pool.__index = Pool;
  
  function Pool:add(x   )      
    self.items[#self.items + 1] = x
    return self
  end
  function Pool:count()         
    return #self.items
  end
function Pool.__init(self) self.items = {} end function Pool.new(...) local self = __lluna_setmetatable({}, Pool) Pool.__init(self, ...) return self end

local Squad = __lluna_setmetatable({}, { __index = Pool }) Squad.__index = Squad;
  
function Squad.__init(self, ...) Pool.__init(self, ...) self.name = "squad" end function Squad.new(...) local self = __lluna_setmetatable({}, Squad) Squad.__init(self, ...) return self end

local function try(n         )                           
  if n > 2 then return false, "far" end
  return true
end

                                     
                       
local function pick               (t   , k   )      
  return t[k]
end

local scores         = { a = 1, b = 2 }
local seen      = { [3] = true }
local maybe           = 4
local sure                       = maybe or 0
local first                          = fact(5)

log("start")
local sq        = Squad.new()
sq:add("a"):add("b")
local ps                = Pool.new()
print(sq:count(), ps:add(1):add(2):count(), sq.name)
print(first, sure, scores.a, seen[3], pick({ x = 7 }, "x"))

local ok, why = try(3)
if not ok then
  local r          = why
  print("refused: " .. r)
end

local a        = 30         
local b        = math.max(a, 10         )
local total        = 0         
for t = a, b + (5         ), 5          do
  total = total + t
end
print(-a, b, total)
