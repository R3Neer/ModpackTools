const PACKAGE_DIR = path self .
use ./Nushell/modpack.nu

def --env --wrapped main [...args: string] {
    let core_name = if $nu.os-info.name == 'windows' { 'modpacktools.exe' } else { 'modpacktools' }
    $env.MODPACKTOOLS_CORE_PATH = ($PACKAGE_DIR | path join $core_name)
    modpack ...$args
}
