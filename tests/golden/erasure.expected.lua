--!nocheck
-- Every kind of type syntax that L1 erases. Output keeps each line in place.
                                      
                                        
                    
             
                         
                                 
   
                                                  

local count          = 0
local k <const>         = "x"
local ok         , why          = true, nil
global pop     ; global *

local function first   (xs     )    
  return xs[1]
end

local function sum(a         , b          , ...         )         
  local total          = a + (b or 0)
  for _, v          in ipairs({ ... }) do
    total = total + v
  end
  return total
end

local m = Map.new                   ()
local u = byId[id] 
local n = (raw           ) + 1
for i          = 1, 3 do
  count = count + i
end
return first           ({ sum(1, 2, 3) })
