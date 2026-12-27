add_library(sshcommon OBJECT
  bpp1.c
  bpp2.c
  bpp-bare.c
  ca-config.c
  censor1.c
  censor2.c
  common.c
  connection1.c
  connection2.c
  crc-attack-detector.c
  gssc.c
  login1.c
  nocompress.c
  pgssapi.c
  portfwd.c
  ../sshpubk.c
  ../sshrand.c
  transient-hostkey-cache.c
  transport2.c
  verstring.c
  x11fwd.c
  zlib.c)

add_library(sftpcommon OBJECT sftpcommon.c)

# Embed the two fixed SSH queries at build time. Client-provided data
# is passed as a separate encoded argument, never as Python or shell text.
foreach(query IN ITEMS agents diff health studio)
  set(src "${CMAKE_CURRENT_SOURCE_DIR}/ws-${query}.py")
  if(query STREQUAL "health")
    set(src "${CMAKE_CURRENT_SOURCE_DIR}/ws-health.sh")
  endif()
  set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${src}")
  file(READ "${src}" script)
  string(REPLACE "\\" "\\\\" script "${script}")
  string(REPLACE "\"" "\\\"" script "${script}")
  string(REPLACE "\n" "\\n\"\n\"" script "${script}")
  configure_file(ws-query.inc.in "ws-${query}.inc" @ONLY)
endforeach()

add_library(sshclient STATIC
  agentf.c
  connection1-client.c
  connection2-client.c
  kex2-client.c
  mainchan.c
  image-channel.c
  sharing.c
  ssh.c
  userauth2-client.c
  $<TARGET_OBJECTS:sshcommon>
  $<TARGET_OBJECTS:all-backends>
  $<TARGET_OBJECTS:logging>)
target_include_directories(sshclient PRIVATE "${CMAKE_CURRENT_BINARY_DIR}")

add_library(sshserver STATIC
  connection1-server.c
  connection2-server.c
  kex2-server.c
  login1-server.c
  server.c
  sesschan.c
  sftpserver.c
  userauth2-server.c
  $<TARGET_OBJECTS:sftpcommon>
  $<TARGET_OBJECTS:sshcommon>)

add_sources_from_current_dir(sftpclient sftp.c)
target_sources(sftpclient PRIVATE $<TARGET_OBJECTS:sftpcommon>)
