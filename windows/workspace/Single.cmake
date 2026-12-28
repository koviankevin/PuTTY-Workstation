# Build the release and the two isolated test variants with the same
# native sources. The desktop DLL is a build intermediate only.
set(ws_ui_dir "${CMAKE_CURRENT_SOURCE_DIR}/workspace")
file(GLOB ws_cs CONFIGURE_DEPENDS "${ws_ui_dir}/*.cs")
set(ws_netron "${CMAKE_BINARY_DIR}/Netron.zip")
add_custom_command(OUTPUT "${ws_netron}"
  COMMAND pwsh.exe -NoProfile -NonInteractive -File "${ws_ui_dir}/Netron.ps1" -Output "${ws_netron}"
  DEPENDS "${ws_ui_dir}/Netron.ps1" "${ws_ui_dir}/Netron-LICENSE.txt"
  VERBATIM)
function(workstation_target target folder test images)
  set(out "${CMAKE_BINARY_DIR}/${folder}")
  set(ui "${out}/obj/Workstation.UI.dll")
  set(bridge "${out}/obj/Desktop.obj")
  set(options)
  set(defines)
  set(checks)
  set(native workstation.c)
  if(test)
    list(APPEND options -TestBuild)
    list(APPEND defines WS_DESKTOP_TEST)
    file(GLOB checks CONFIGURE_DEPENDS "${CMAKE_SOURCE_DIR}/test/workstation/*.cs")
  endif()
  if(images)
    list(APPEND defines WORKSTATION_SCREEN_TEST)
    set(native "${CMAKE_SOURCE_DIR}/test/workstation/windows/fixture.c")
  endif()
  add_custom_command(OUTPUT "${ui}"
    COMMAND pwsh.exe -NoProfile -NonInteractive -File "${ws_ui_dir}/Build.ps1"
            -Output "${out}/obj" -Viewer "${ws_netron}" ${options}
    DEPENDS ${ws_cs} ${checks} "${ws_netron}" "${ws_ui_dir}/Workspace.xaml" "${ws_ui_dir}/Build.ps1"
    VERBATIM)
  add_custom_command(OUTPUT "${bridge}"
    COMMAND "${CMAKE_C_COMPILER}" /nologo /c /clr /MD /O2 /Fo${bridge}
            $<$<BOOL:${test}>:/DWS_DESKTOP_TEST> "${ws_ui_dir}/Desktop.cpp"
    DEPENDS "${ws_ui_dir}/Desktop.cpp" "${ui}"
    COMMAND_EXPAND_LISTS VERBATIM)
  add_executable(${target} WIN32 EXCLUDE_FROM_ALL
    ${native} window.c putty.c help.c "${CMAKE_SOURCE_DIR}/stubs/no-console.c"
    putty.rc "${bridge}" $<TARGET_OBJECTS:putty-be-list>)
  target_compile_definitions(${target} PRIVATE PUTTY_WORKSTATION WS_SINGLE_EXE ${defines})
  add_dependencies(${target} generated_licence_h)
  target_link_libraries(${target} ole32 windowscodecs uuid guiterminal guimisc
    eventloop sshclient otherbackends settings network crypto utils ${platform_libraries})
  target_link_options(${target} PRIVATE "/ASSEMBLYRESOURCE:${ui},Workstation.UI.dll")
  set_target_properties(${target} PROPERTIES OUTPUT_NAME "PuTTY-Workstation"
    RUNTIME_OUTPUT_DIRECTORY "${out}")
endfunction()
workstation_target(workstation release OFF OFF)
workstation_target(workstation_test ui ON OFF)
workstation_target(workstation_test_images ui-fixture ON ON)
