# NOC Configuration Simplification

## Summary
Removed the `Noc` wrapper section from configuration and flattened the structure to use `DefaultNoc` directly.

## Changes Made

### 1. Configuration Structure

**Before:**
```json
"Argus": {
  "Noc": {
    "DefaultNoc": {
      "CreateNocBehavior": { ... },
      "CancelNocBehavior": { ... }
    }
  }
}
```

**After:**
```json
"Argus": {
  "DefaultNoc": {
    "CreateNocBehavior": { ... },
    "CancelNocBehavior": { ... }
  }
}
```

### 2. Files Modified

#### Configuration Files
- **argus/src/Argus/appsettings.json**
  - Removed `"Noc"` wrapper
  - `"DefaultNoc"` is now a direct child of `"Argus"`

#### Configuration Models
- **argus/src/Argus/Configuration/NocConfiguration.cs** → **DefaultNocConfiguration.cs**
  - Removed `NocConfiguration` class (wrapper)
  - Kept `DefaultNocConfiguration` as the main configuration class
  - File renamed to match the class name

- **argus/src/Argus/Configuration/ArgusConfiguration.cs**
  - Changed: `public NocConfiguration Noc { get; set; }`
  - To: `public DefaultNocConfiguration DefaultNoc { get; set; }`

#### Service Registration
- **argus/src/Argus/Program.cs**
  - Changed: `builder.Services.Configure<NocConfiguration>(...GetSection("Argus:Noc"))`
  - To: `builder.Services.Configure<DefaultNocConfiguration>(...GetSection("Argus:DefaultNoc"))`

#### Service Dependencies
- **argus/src/Argus/Services/Noc/SuppressionCache.cs**
  - Changed constructor parameter: `IOptions<NocConfiguration>` → `IOptions<DefaultNocConfiguration>`
  - Changed field: `NocConfiguration _config` → `DefaultNocConfiguration _config`
  - Updated usage: `_config.DefaultNoc.CreateNocBehavior` → `_config.CreateNocBehavior`

- **argus/src/Argus/Services/Noc/NocQueueService.cs**
  - Removed unused `NocConfiguration` dependency entirely
  - Removed `_config` field (was never used)

### 3. Benefits

1. **Simpler Configuration Structure**
   - One less nesting level in appsettings.json
   - More intuitive configuration path: `Argus:DefaultNoc` instead of `Argus:Noc:DefaultNoc`

2. **Cleaner Code**
   - Direct access to configuration properties
   - Removed unnecessary wrapper class

3. **Consistency**
   - Matches the pattern of other configuration sections (K8sLayer, Watchdog, etc.)

### 4. Verification

✅ Build succeeded with no errors or warnings  
✅ No diagnostics issues  
✅ All references updated correctly

## Migration Guide

If you have custom appsettings files, update them as follows:

**Old:**
```json
"Argus": {
  "Noc": {
    "DefaultNoc": {
      "CreateNocBehavior": { ... },
      "CancelNocBehavior": { ... }
    }
  }
}
```

**New:**
```json
"Argus": {
  "DefaultNoc": {
    "CreateNocBehavior": { ... },
    "CancelNocBehavior": { ... }
  }
}
```

Simply remove the `"Noc"` wrapper and move `"DefaultNoc"` up one level.

